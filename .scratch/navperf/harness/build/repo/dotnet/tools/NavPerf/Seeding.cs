// Deterministic realistic seed data: school identity, sections, ~2000 students with
// files, absences and movements for the active year/cycle. Adapted from
// dotnet/tests/Pencil2.App.Tests/Benchmarks/LookupBenchmarkHarness.cs so the page
// view-models render real rows instead of empty states.
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace NavPerf;

internal static class Seeding
{
    private const int StudentBatchSize = 1000;

    private static readonly string[] FirstNames =
    [
        "Salma", "Yasmine", "Omar", "Sara", "Mehdi", "Khadija",
        "Rania", "Taha", "Nour", "Anas", "Hiba", "Adam",
    ];

    private static readonly string[] LastNames =
    [
        "Benali", "El Fassi", "Tazi", "Berrada", "Idrissi", "Ouazzani",
        "Cherkaoui", "Moussaoui", "Bennani", "El Amrani", "Squalli", "Boulahdoud",
    ];

    private static readonly string[] AlefVariants = ["أحمد", "إحمد", "احمد"];

    private static readonly string[] FallbackLevels = ["TC", "1BAC", "2BAC"];

    private static readonly string[] DocKeys = ["cin", "photo", "birth_cert", "residence"];

    public static async Task<string> SeedAsync(
        IServiceProvider services,
        OpenCounter counter,
        string year,
        string cycle,
        int total,
        HarnessLog log)
    {
        IDbContextFactory<Pencil2DbContext> factory =
            services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();

        await SeedSchoolIdentityAsync(services, year, cycle, log);
        (List<string> levels, int sections) = await SeedSectionsAsync(factory, year, cycle, log);
        List<Student> students = await SeedStudentsAsync(factory, year, cycle, total, levels, log);
        (int files, int absences, int movements) = await SeedChildrenAsync(factory, year, cycle, students, log);

        int stored = 0;
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            stored = await db.Students.CountAsync();
        }

        counter.EfConnectionOpens.Reset();
        return $"students={stored} (seeded {students.Count}), files={files}, absences={absences}, " +
               $"movements={movements}, sections={sections}, levels={string.Join('/', levels)}";
    }

    private static async Task SeedSchoolIdentityAsync(
        IServiceProvider services,
        string year,
        string cycle,
        HarnessLog log)
    {
        ISchoolIdentityStore store = services.GetRequiredService<ISchoolIdentityStore>();
        SchoolIdentity identity = await store.GetAsync();
        await store.SaveAsync(identity with
        {
            Country = "المملكة المغربية",
            Ministry = "وزارة التربية الوطنية والتعليم الأولي والرياضة",
            Academy = "أكاديمية جهة الدار البيضاء سطات",
            Directorate = "المديرية الإقليمية عين الشق",
            SchoolName = "ثانوية NavPerf النموذجية",
            SchoolCode = "NAVPERF01",
            DirectorName = "مدير(ة) المؤسسة",
            DirectorTitle = "مدير(ة) المؤسسة",
            City = "الدار البيضاء",
            Commune = "عين الشق",
            SchoolYear = year,
            FooterText = "NavPerf harness seed",
        });
        log.Info($"seeded school identity (year={year})");
    }

    private static async Task<(List<string> Levels, int Sections)> SeedSectionsAsync(
        IDbContextFactory<Pencil2DbContext> factory,
        string year,
        string cycle,
        HarnessLog log)
    {
        List<string> levels;
        int sections;
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            levels = await db.EducationLevels.AsNoTracking()
                .Where(level => level.CycleCode == cycle && !level.IsWildcard)
                .OrderBy(level => level.SortOrder)
                .Select(level => level.LevelCode)
                .ToListAsync();
            if (levels.Count == 0)
            {
                levels = [.. FallbackLevels];
            }

            HashSet<string> existing = (await db.Sections.IgnoreQueryFilters()
                    .Where(section => section.SchoolYear == year && section.CycleCode == cycle)
                    .Select(section => section.SectionCode)
                    .ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            for (int i = 1; i <= 10; i++)
            {
                string code = "SEC-" + i.ToString("00", CultureInfo.InvariantCulture);
                if (existing.Contains(code))
                {
                    continue;
                }

                db.Sections.Add(new Section
                {
                    SectionCode = code,
                    RawName = "القسم " + i.ToString(CultureInfo.InvariantCulture),
                    NormalizedName = code.ToLowerInvariant(),
                    CycleCode = cycle,
                    LevelCode = levels[(i - 1) % levels.Count],
                    SchoolYear = year,
                    IsActive = true,
                    NormalizerVersion = 1,
                });
            }

            await db.SaveChangesAsync();
            sections = await db.Sections.IgnoreQueryFilters()
                .CountAsync(section => section.SchoolYear == year && section.CycleCode == cycle);
        }

        log.Info($"seeded sections={sections} levels={string.Join('/', levels)}");
        return (levels, sections);
    }

    private static async Task<List<Student>> SeedStudentsAsync(
        IDbContextFactory<Pencil2DbContext> factory,
        string year,
        string cycle,
        int total,
        IReadOnlyList<string> levels,
        HarnessLog log)
    {
        List<Student> students = new(total);
        using (AuditSaveChangesInterceptor.WithReason("navperf-seed-students"))
        {
            for (int start = 0; start < total; start += StudentBatchSize)
            {
                int end = Math.Min(start + StudentBatchSize, total);
                List<Student> batch = new(end - start);
                for (int i = start; i < end; i++)
                {
                    batch.Add(NewStudent(year, cycle, i, levels));
                }

                await using (Pencil2DbContext db = factory.CreateDbContext())
                {
                    db.Students.AddRange(batch);
                    await db.SaveChangesAsync();
                }

                students.AddRange(batch);
                log.Info($"  students {end}/{total}");
            }
        }

        return students;
    }

    private static Student NewStudent(
        string year,
        string cycle,
        int index,
        IReadOnlyList<string> levels)
    {
        string first = index % 400 == 0
            ? "Zyqxwrbl"
            : index % 7 == 0
                ? AlefVariants[(index / 7) % AlefVariants.Length]
                : FirstNames[index % FirstNames.Length];
        string last = LastNames[(index / 3) % LastNames.Length];

        StudentStatus status = StudentStatus.Active;
        int band = index % 20;
        if (band == 18)
        {
            status = StudentStatus.Dropout;
        }
        else if (band == 19)
        {
            int pick = (index / 20) % 3;
            status = pick == 0 ? StudentStatus.Expelled : pick == 1 ? StudentStatus.NotEnrolled : StudentStatus.TransferredIn;
        }

        string fullName = first + " " + last;
        return new Student
        {
            Code = "NAVPERF-" + index.ToString("D5", CultureInfo.InvariantCulture),
            FullName = fullName,
            FamilyName = index % 2 == 0 ? last : null,
            NormalizedFullName = LookupNormalizer.Normalize(fullName),
            NormalizerVersion = LookupNormalizer.Version,
            BirthDate = new DateOnly(2008 + (index % 8), (index % 12) + 1, (index % 28) + 1),
            BirthPlace = "Casablanca",
            Gender = index % 2 == 0 ? "M" : "F",
            Section = SectionFor(index),
            Level = levels[index % levels.Count],
            SchoolName = "NavPerf School",
            SchoolYear = year,
            Status = status,
            RegistrationType = "new",
            CycleCode = cycle,
        };
    }

    private static string SectionFor(int index) =>
        "SEC-" + ((index % 10) + 1).ToString("00", CultureInfo.InvariantCulture);

    private static async Task<(int Files, int Absences, int Movements)> SeedChildrenAsync(
        IDbContextFactory<Pencil2DbContext> factory,
        string year,
        string cycle,
        List<Student> students,
        HarnessLog log)
    {
        string[] months = MonthKeys(year);
        List<StudentFile> files = new(students.Count * DocKeys.Length);
        List<Absence> absences = new(students.Count);
        List<StudentMovement> movements = new(students.Count / 8);
        for (int i = 0; i < students.Count; i++)
        {
            Student student = students[i];
            for (int d = 0; d < DocKeys.Length; d++)
            {
                files.Add(new StudentFile
                {
                    StudentId = student.Id,
                    DocKey = DocKeys[d],
                    IsPresent = (i + d) % 5 != 0,
                    SchoolYear = year,
                    CycleCode = cycle,
                });
            }

            if (i % 5 < 3)
            {
                int rows = 1 + (i % 3);
                for (int k = 0; k < rows; k++)
                {
                    string month = months[(i + k) % months.Length];
                    absences.Add(new Absence
                    {
                        StudentId = student.Id,
                        StudentCode = student.Code,
                        Month = month,
                        AbsenceType = (i + k) % 2 == 0 ? AbsenceType.Justified : AbsenceType.Unjustified,
                        Hours = 1 + ((i + k) % 4),
                        SchoolYear = year,
                        CycleCode = cycle,
                    });
                }
            }

            StudentMovement? movement = MovementFor(student, i, year, cycle);
            if (movement is not null)
            {
                movements.Add(movement);
            }
        }

        await SaveBatchesAsync(factory, files, 4000, "files", log);
        await SaveBatchesAsync(factory, absences, 4000, "absences", log);
        await SaveBatchesAsync(factory, movements, 4000, "movements", log);
        return (files.Count, absences.Count, movements.Count);
    }

    private static StudentMovement? MovementFor(Student student, int index, string year, string cycle)
    {
        if (student.Status == StudentStatus.Active)
        {
            if (index % 25 != 0)
            {
                return null;
            }

            return new StudentMovement
            {
                StudentId = student.Id,
                MovementType = MovementType.Internal,
                FromSection = student.Section,
                ToSection = SectionFor(index + 1),
                MovementDate = YearStart(year).AddMonths(3).AddDays(1),
                SchoolYear = year,
                CycleCode = cycle,
            };
        }

        return new StudentMovement
        {
            StudentId = student.Id,
            MovementType = student.Status switch
            {
                StudentStatus.Dropout => MovementType.Dropout,
                StudentStatus.Expelled => MovementType.Expulsion,
                StudentStatus.NotEnrolled => MovementType.NotEnrolled,
                _ => MovementType.TransferredIn,
            },
            MovementDate = YearStart(year).AddMonths(4).AddDays(14),
            Notes = "navperf seed evidence",
            SchoolYear = year,
            CycleCode = cycle,
        };
    }

    private static async Task SaveBatchesAsync<T>(
        IDbContextFactory<Pencil2DbContext> factory,
        List<T> rows,
        int batchSize,
        string label,
        HarnessLog log)
        where T : class
    {
        using (AuditSaveChangesInterceptor.WithReason("navperf-seed-" + label))
        {
            for (int start = 0; start < rows.Count; start += batchSize)
            {
                int count = Math.Min(batchSize, rows.Count - start);
                await using (Pencil2DbContext db = factory.CreateDbContext())
                {
                    db.Set<T>().AddRange(rows.GetRange(start, count));
                    await db.SaveChangesAsync();
                }

                log.Info($"  {label} {start + count}/{rows.Count}");
            }
        }
    }

    private static DateOnly YearStart(string year)
    {
        int startYear = int.Parse(year.AsSpan(0, 4), CultureInfo.InvariantCulture);
        return new DateOnly(startYear, 9, 1);
    }

    private static string[] MonthKeys(string year)
    {
        int startYear = int.Parse(year.AsSpan(0, 4), CultureInfo.InvariantCulture);
        string[] months = new string[10];
        for (int i = 0; i < 10; i++)
        {
            int monthNumber = i < 4 ? 9 + i : i - 3;
            int calendarYear = i < 4 ? startYear : startYear + 1;
            months[i] = string.Concat(
                calendarYear.ToString(CultureInfo.InvariantCulture),
                "-",
                monthNumber.ToString("00", CultureInfo.InvariantCulture));
        }

        return months;
    }
}
