// STEP 4 lookup benchmark harness: encrypted-DB setup, deterministic seeding,
// and timing helpers shared by LookupBenchmarks. Uses only stable repository
// and EF APIs so it stays re-runnable after the other lookup steps merge
// (lookup parents are seeded ahead of the roster for the step-3 FKs).

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.App.Tests.Benchmarks;

internal sealed record BenchmarkSeedResult(
    int Students,
    int AbsenceRows,
    double AbsenceHours,
    int AbsenceStudents,
    int FileRows,
    int MovementRows,
    int NonActive,
    int Dropouts,
    int SelectiveSearchHits,
    int BroadSearchHits,
    int SectionScopeHits,
    int FirstStudentPresentDocs,
    IReadOnlyList<string> SampleCodes,
    IReadOnlyList<string> BareAlefCodes,
    int AhmedTotal);

internal static class LookupBenchmarkHarness
{
    public const string SchoolYear = "2026/2027";

    public const int StudentsPerScale = 2000;

    public const int StudentBatchSize = 1000;

    public const string SelectiveTerm = "zyqxwrbl";

    public const string BroadTerm = "salma";

    public const string ArabicTerm = "احمد";

    public static string Cycle => CycleCodes.Collegial;

    public static string StudentCode(int scale, int index) =>
        string.Concat(
            "BENCH-",
            scale.ToString(CultureInfo.InvariantCulture),
            "-",
            index.ToString("D5", CultureInfo.InvariantCulture));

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

    private static readonly string[] Levels = ["TC", "1BAC", "2BAC"];

    private static readonly string[] DocKeys = ["cin", "photo", "birth_cert", "residence"];

    private static readonly (int Year, int Month)[] AbsenceMonths =
    [
        (2025, 9), (2025, 10), (2025, 11), (2025, 12),
        (2026, 1), (2026, 2), (2026, 3), (2026, 4), (2026, 5), (2026, 6),
    ];

    /// <summary>
    /// TestHost with a provisioned key and a schema created from the current
    /// model: a genuinely encrypted SQLCipher file (the header assertion proves
    /// it is not plaintext). EnsureCreated rather than MigrateAsync because the
    /// parent baseline regen is still pending (step-2A precedent); it stays
    /// valid for post-merge re-runs.
    /// </summary>
    public static async Task<TestHost> CreateEncryptedHostAsync()
    {
        TestHost? pending = new();
        try
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            pending.Services.GetRequiredService<DatabaseKeySource>().Provision(key);
            IDbContextFactory<Pencil2DbContext> factory =
                pending.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.EnsureCreatedAsync().ConfigureAwait(false);
            }

            await AssertEncryptedHeaderAsync(pending.DbPath).ConfigureAwait(false);
            TestHost ready = pending;
            pending = null;
            return ready;
        }
        finally
        {
            pending?.Dispose();
        }
    }

    public static async Task<(BenchmarkSeedResult Seed, TimeSpan Elapsed)> SeedAsync(
        IDbContextFactory<Pencil2DbContext> factory, int scale, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(log);
        Stopwatch watch = Stopwatch.StartNew();
        int total = StudentsPerScale * scale;
        List<Student> students = new(total);

        await SeedLookupParentsAsync(factory).ConfigureAwait(false);

        using (AuditSaveChangesInterceptor.WithReason("lookup-benchmark-seed"))
        {
            for (int start = 0; start < total; start += StudentBatchSize)
            {
                int end = Math.Min(start + StudentBatchSize, total);
                List<Student> batch = new(end - start);
                for (int i = start; i < end; i++)
                {
                    batch.Add(NewStudent(scale, i));
                }

                using (Pencil2DbContext context = factory.CreateDbContext())
                {
                    context.Students.AddRange(batch);
                    await context.SaveChangesAsync().ConfigureAwait(false);
                }

                students.AddRange(batch);
                log(SeedProgress("students", end, total));
            }

            await SeedChildrenAsync(factory, students, log).ConfigureAwait(false);
        }

        watch.Stop();
        BenchmarkSeedResult seed = Describe(students, total);
        log(SeedProgress("seeded", total, total) + " in " + FormatMs(watch.Elapsed.TotalMilliseconds));
        return (seed, watch.Elapsed);
    }

    public static async Task<(double Mean, double Min, double Max)> TimeAsync(Func<Task> action, int iterations)
    {
        ArgumentNullException.ThrowIfNull(action);
        await action().ConfigureAwait(false);
        double min = double.MaxValue;
        double max = 0;
        double total = 0;
        for (int i = 0; i < iterations; i++)
        {
            Stopwatch watch = Stopwatch.StartNew();
            await action().ConfigureAwait(false);
            watch.Stop();
            double ms = watch.Elapsed.TotalMilliseconds;
            min = Math.Min(min, ms);
            max = Math.Max(max, ms);
            total += ms;
        }

        return (total / iterations, min, max);
    }

    public static (double Mean, double Min, double Max) TimeSync(Action action, int iterations)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
        double min = double.MaxValue;
        double max = 0;
        double total = 0;
        for (int i = 0; i < iterations; i++)
        {
            Stopwatch watch = Stopwatch.StartNew();
            action();
            watch.Stop();
            double ms = watch.Elapsed.TotalMilliseconds;
            min = Math.Min(min, ms);
            max = Math.Max(max, ms);
            total += ms;
        }

        return (total / iterations, min, max);
    }

    public static string FormatMs(double milliseconds) =>
        milliseconds.ToString("F1", CultureInfo.InvariantCulture) + " ms";

    public static string FormatTable(
        IReadOnlyList<(string Scenario, double Mean, double Min, double Max)> rows, int scale, int students)
    {
        StringBuilder builder = new();
        builder.Append("scale ");
        builder.Append(scale.ToString(CultureInfo.InvariantCulture));
        builder.Append(" (");
        builder.Append(students.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine(" students, SQLCipher):");
        foreach ((string scenario, double mean, double min, double max) in rows)
        {
            builder.Append("  ");
            builder.Append(scenario);
            builder.Append(": mean ");
            builder.Append(FormatMs(mean));
            builder.Append(" min ");
            builder.Append(FormatMs(min));
            builder.Append(" max ");
            builder.AppendLine(FormatMs(max));
        }

        return builder.ToString();
    }

    private static async Task SeedLookupParentsAsync(IDbContextFactory<Pencil2DbContext> factory)
    {
        // Step-3 FKs: students reference (section, cycle, year), so the
        // benchmark seeds its lookup parents ahead of the roster.
        using Pencil2DbContext context = factory.CreateDbContext();
        context.Cycles.Add(new Cycle { Code = Cycle, LabelAr = Cycle });
        context.EducationLevels.Add(
            new EducationLevel { LevelCode = "BENCH", CycleCode = Cycle, LabelAr = "Benchmark" });
        for (int i = 1; i <= 10; i++)
        {
            string code = "SEC-" + i.ToString("00", CultureInfo.InvariantCulture);
            context.Sections.Add(new Section
            {
                SectionCode = code, RawName = code, NormalizedName = code.ToLowerInvariant(),
                CycleCode = Cycle, LevelCode = "BENCH", SchoolYear = SchoolYear,
            });
        }

        await context.SaveChangesAsync().ConfigureAwait(false);
    }

    private static Student NewStudent(int scale, int index)
    {
        string first;
        if (index % 400 == 0)
        {
            first = "Zyqxwrbl";
        }
        else if (index % 7 == 0)
        {
            first = AlefVariants[(index / 7) % AlefVariants.Length];
        }
        else
        {
            first = FirstNames[index % FirstNames.Length];
        }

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
            Code = StudentCode(scale, index),
            FullName = fullName,
            FamilyName = index % 2 == 0 ? last : null,
            NormalizedFullName = LookupNormalizer.Normalize(fullName),
            NormalizerVersion = LookupNormalizer.Version,
            BirthDate = new DateOnly(2008 + (index % 8), (index % 12) + 1, (index % 28) + 1),
            BirthPlace = "Casablanca",
            Gender = index % 2 == 0 ? "M" : "F",
            Section = SectionFor(index),
            Level = Levels[index % Levels.Length],
            SchoolName = "Benchmark School",
            SchoolYear = SchoolYear,
            Status = status,
            RegistrationType = "new",
            CycleCode = Cycle,
        };
    }

    private static string SectionFor(int index) =>
        "SEC-" + ((index % 10) + 1).ToString("00", CultureInfo.InvariantCulture);

    private static async Task SeedChildrenAsync(
        IDbContextFactory<Pencil2DbContext> factory, List<Student> students, Action<string> log)
    {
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
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                });
            }

            if (i % 5 < 3)
            {
                int rows = 1 + (i % 3);
                for (int k = 0; k < rows; k++)
                {
                    (int year, int month) = AbsenceMonths[(i + k) % AbsenceMonths.Length];
                    absences.Add(new Absence
                    {
                        StudentId = student.Id,
                        StudentCode = student.Code,
                        Month = MonthKey(year, month),
                        AbsenceType = (i + k) % 2 == 0 ? AbsenceType.Justified : AbsenceType.Unjustified,
                        Hours = 1 + ((i + k) % 4),
                        SchoolYear = SchoolYear,
                        CycleCode = Cycle,
                    });
                }
            }

            StudentMovement? movement = MovementFor(student, i);
            if (movement is not null)
            {
                movements.Add(movement);
            }
        }

        await SaveBatchesAsync(factory, files, 4000, "files", log).ConfigureAwait(false);
        await SaveBatchesAsync(factory, absences, 4000, "absences", log).ConfigureAwait(false);
        await SaveBatchesAsync(factory, movements, 4000, "movements", log).ConfigureAwait(false);
    }

    private static StudentMovement? MovementFor(Student student, int index)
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
                MovementDate = new DateOnly(2025, 12, 1),
                SchoolYear = SchoolYear,
                CycleCode = Cycle,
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
            MovementDate = new DateOnly(2026, 1, 15),
            Notes = "benchmark evidence",
            SchoolYear = SchoolYear,
            CycleCode = Cycle,
        };
    }

    private static async Task SaveBatchesAsync<T>(
        IDbContextFactory<Pencil2DbContext> factory, List<T> rows, int batchSize, string label, Action<string> log)
        where T : class
    {
        for (int start = 0; start < rows.Count; start += batchSize)
        {
            int count = Math.Min(batchSize, rows.Count - start);
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                context.Set<T>().AddRange(rows.GetRange(start, count));
                await context.SaveChangesAsync().ConfigureAwait(false);
            }

            log(SeedProgress(label, start + count, rows.Count));
        }
    }

    private static BenchmarkSeedResult Describe(List<Student> students, int total)
    {
        int absenceStudents = 0;
        double absenceHours = 0;
        int absenceRows = 0;
        for (int i = 0; i < total; i++)
        {
            if (i % 5 < 3)
            {
                absenceStudents++;
                int rows = 1 + (i % 3);
                for (int k = 0; k < rows; k++)
                {
                    absenceRows++;
                    absenceHours += 1 + ((i + k) % 4);
                }
            }
        }

        List<string> sampleCodes = new();
        List<string> bareAlefCodes = new();
        int activeInternal = 0;
        int selective = 0;
        int broad = 0;
        int scoped = 0;
        int nonActive = 0;
        int dropouts = 0;
        int ahmed = 0;
        for (int i = 0; i < students.Count; i++)
        {
            Student student = students[i];
            if (i % 50 == 0)
            {
                sampleCodes.Add(student.Code);
            }

            if (student.FullName.Contains(SelectiveTerm, StringComparison.OrdinalIgnoreCase))
            {
                selective++;
            }

            if (student.FullName.Contains(BroadTerm, StringComparison.OrdinalIgnoreCase))
            {
                broad++;
            }

            if (student.Status != StudentStatus.Active)
            {
                nonActive++;
            }
            else if (i % 25 == 0)
            {
                activeInternal++;
            }

            if (student.Status == StudentStatus.Dropout)
            {
                dropouts++;
            }

            if (student.Status != StudentStatus.Active &&
                string.Equals(student.Section, "SEC-01", StringComparison.Ordinal) &&
                (student.FullName.Contains(BroadTerm, StringComparison.OrdinalIgnoreCase) ||
                 student.Code.Contains(BroadTerm, StringComparison.OrdinalIgnoreCase)))
            {
                scoped++;
            }

            if (student.FullName.Contains("حمد", StringComparison.Ordinal))
            {
                ahmed++;
                if (student.FullName.StartsWith(AlefVariants[2] + " ", StringComparison.Ordinal))
                {
                    bareAlefCodes.Add(student.Code);
                }
            }
        }

        int presentDocs = 0;
        for (int d = 0; d < DocKeys.Length; d++)
        {
            if (d % 5 != 0)
            {
                presentDocs++;
            }
        }

        int movementRows = nonActive + activeInternal;
        return new BenchmarkSeedResult(
            total, absenceRows, absenceHours, absenceStudents, total * DocKeys.Length, movementRows,
            nonActive, dropouts, selective, broad, scoped, presentDocs,
            sampleCodes, bareAlefCodes, ahmed);
    }

    private static string MonthKey(int year, int month) =>
        string.Concat(
            year.ToString(CultureInfo.InvariantCulture),
            "-",
            month.ToString("00", CultureInfo.InvariantCulture));

    private static string SeedProgress(string label, int done, int total) =>
        string.Concat(
            label,
            " ",
            done.ToString(CultureInfo.InvariantCulture),
            "/",
            total.ToString(CultureInfo.InvariantCulture));

    private static async Task AssertEncryptedHeaderAsync(string dbPath)
    {
        byte[] header = new byte[16];
        await using (FileStream stream = new(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            await stream.ReadExactlyAsync(header).ConfigureAwait(false);
        }

        Assert.NotEqual("SQLite format 3\0", Encoding.ASCII.GetString(header));
    }
}
