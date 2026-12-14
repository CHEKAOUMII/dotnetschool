using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Xunit;

namespace Pencil2.Server.Tests;

/// <summary>
/// End-to-end test host factory backing <c>Pencil2.Server</c> with a dedicated temporary SQLite database.
/// </summary>
public sealed class Pencil2ServerTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    // Usernames are preserved literally from the pre-ADR-0004 fixtures; only the
    // stored role changed (principal -> directeur, supervisor -> censeur,
    // external guardian -> surveillant).
    public const string PrincipalUserName = "principal";
    public const string SupervisorUserName = "supervisor";
    public const string GuardianUserName = "guardian";
    public const string SpecialisteUserName = "specialiste";
    public const string TestPassword = "TestPassword#2026";

    public const string CollegialSection = "1AC-1";
    public const string QualifiantSection = "2BAC-1";

    public const string CollegialStudent1Code = "STU-1AC-001";
    public const string CollegialStudent2Code = "STU-1AC-002";
    public const string QualifiantStudent1Code = "STU-2BAC-001";

    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(),
        $"pencil2-server-tests-{Guid.NewGuid():N}.db");

    private readonly string _stagedUploadsDir = Path.Combine(
        Path.GetTempPath(),
        $"pencil2-server-staged-{Guid.NewGuid():N}");

    public string CurrentSchoolYear { get; } =
        SchoolYearCalendar.FromDateTime(DateTimeOffset.UtcNow);

    public string HistoricalSchoolYear { get; } =
        SchoolYearCalendar.GetPreviousYear(
            SchoolYearCalendar.GetPreviousYear(
                SchoolYearCalendar.FromDateTime(DateTimeOffset.UtcNow)));

    public long PrincipalUserId { get; private set; }

    public long SupervisorUserId { get; private set; }

    public long GuardianUserId { get; private set; }

    public long SpecialisteUserId { get; private set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("Database:ConnectionString", _dbPath);
        builder.UseSetting("Server:MinClientVersion", "0.1.0");
        builder.UseSetting("Server:AuthRateLimitPermitLimit", "10000");
        builder.UseSetting("StagedUploads:RootDirectory", _stagedUploadsDir);
    }

    protected override void ConfigureClient(HttpClient client)
    {
        client.DefaultRequestHeaders.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, "0.1.0");
    }

    public Pencil2HttpPilotClient CreatePilotClient() => new(CreateClient());

    public Pencil2DbContext CreateDbContext() =>
        Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContext();

    public Pencil2DbContext CreateUnguardedDbContext()
    {
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;
        return new Pencil2DbContext(options, TimeProvider.System, Pencil2.Domain.Common.SystemCurrentUser.Instance);
    }

    public static DateOnly GetValidAbsenceDate(int nonSundayDaysBack = 0)
    {
        DateOnly candidate = DateOnly.FromDateTime(DateTime.UtcNow);
        while (candidate.DayOfWeek == DayOfWeek.Sunday)
        {
            candidate = candidate.AddDays(-1);
        }

        for (int i = 0; i < nonSundayDaysBack; i++)
        {
            candidate = candidate.AddDays(-1);
            while (candidate.DayOfWeek == DayOfWeek.Sunday)
            {
                candidate = candidate.AddDays(-1);
            }
        }

        return candidate;
    }

    public async Task InitializeAsync()
    {
        IDbContextFactory<Pencil2DbContext> dbFactory =
            Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        IPasswordHasher passwordHasher = Services.GetRequiredService<IPasswordHasher>();
        ISchoolCalendar schoolCalendar = Services.GetRequiredService<ISchoolCalendar>();

        await using (Pencil2DbContext db = await dbFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();

            IDbContextFactory<ServerOperationalDbContext> operationalFactory =
                Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
            await using (ServerOperationalDbContext operationalDb = await operationalFactory.CreateDbContextAsync())
            {
                await operationalDb.EnsureOperationalSchemaAsync();
            }

            db.Cycles.AddRange(
                new Cycle
                {
                    Code = CycleCodes.Primary,
                    LabelAr = "الابتدائي",
                    SortOrder = 1,
                    IsActive = true,
                },
                new Cycle
                {
                    Code = CycleCodes.Collegial,
                    LabelAr = "الثانوي الإعدادي",
                    SortOrder = 2,
                    IsActive = true,
                },
                new Cycle
                {
                    Code = CycleCodes.Qualifiant,
                    LabelAr = "الثانوي التأهيلي",
                    SortOrder = 3,
                    IsActive = true,
                });

            db.EducationLevels.AddRange(
                new EducationLevel
                {
                    LevelCode = "1AC",
                    CycleCode = CycleCodes.Collegial,
                    LabelAr = "الأولى إعدادي",
                    SortOrder = 1,
                    IsActive = true,
                },
                new EducationLevel
                {
                    LevelCode = "2BAC",
                    CycleCode = CycleCodes.Qualifiant,
                    LabelAr = "الثانية بكالوريا",
                    SortOrder = 1,
                    IsActive = true,
                });

            SchoolYearCalendar currentCalendar = SchoolYearCalendar.CreateDefault(CurrentSchoolYear);
            SchoolYearCalendar historicalCalendar = SchoolYearCalendar.CreateDefault(HistoricalSchoolYear);

            db.SchoolYears.AddRange(
                new SchoolYearRow
                {
                    SchoolYear = currentCalendar.SchoolYear,
                    State = SchoolYearState.Active,
                    StartDate = currentCalendar.StartDate,
                    EndDate = currentCalendar.EndDate,
                },
                new SchoolYearRow
                {
                    SchoolYear = historicalCalendar.SchoolYear,
                    State = SchoolYearState.Closed,
                    StartDate = historicalCalendar.StartDate,
                    EndDate = historicalCalendar.EndDate,
                    ClosedAt = DateTime.UtcNow.AddYears(-2),
                });

            await db.SaveChangesAsync();
            await schoolCalendar.RefreshAsync();

            db.Sections.AddRange(
                new Section
                {
                    SectionCode = CollegialSection,
                    RawName = CollegialSection,
                    NormalizedName = "1ac-1",
                    CycleCode = CycleCodes.Collegial,
                    LevelCode = "1AC",
                    SchoolYear = CurrentSchoolYear,
                    IsActive = true,
                },
                new Section
                {
                    SectionCode = QualifiantSection,
                    RawName = QualifiantSection,
                    NormalizedName = "2bac-1",
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "2BAC",
                    SchoolYear = CurrentSchoolYear,
                    IsActive = true,
                });

            string passwordHash = passwordHasher.Hash(TestPassword);
            // FullName starts as the username, mirroring the ADR 0004 backfill for
            // accounts created before full names existed. No per-user cycle rows
            // are seeded: every stored role may select every supported cycle.
            UserAccount principal = new()
            {
                Name = PrincipalUserName,
                FullName = PrincipalUserName,
                Email = "principal@school.local",
                Role = Roles.Directeur,
                PasswordHash = passwordHash,
                Disabled = false,
                MustChangePassword = false,
                CreatedAt = DateTime.UtcNow,
            };
            UserAccount supervisor = new()
            {
                Name = SupervisorUserName,
                FullName = SupervisorUserName,
                Email = "supervisor@school.local",
                Role = Roles.Censeur,
                PasswordHash = passwordHash,
                Disabled = false,
                MustChangePassword = false,
                CreatedAt = DateTime.UtcNow,
            };
            UserAccount guardian = new()
            {
                Name = GuardianUserName,
                FullName = GuardianUserName,
                Email = "guardian@school.local",
                Role = Roles.Surveillant,
                PasswordHash = passwordHash,
                Disabled = false,
                MustChangePassword = false,
                CreatedAt = DateTime.UtcNow,
            };
            UserAccount specialiste = new()
            {
                Name = SpecialisteUserName,
                FullName = SpecialisteUserName,
                Email = "specialiste@school.local",
                Role = Roles.Specialiste,
                PasswordHash = passwordHash,
                Disabled = false,
                MustChangePassword = false,
                CreatedAt = DateTime.UtcNow,
            };

            db.Users.AddRange(principal, supervisor, guardian, specialiste);
            await db.SaveChangesAsync();

            PrincipalUserId = principal.Id;
            SupervisorUserId = supervisor.Id;
            GuardianUserId = guardian.Id;
            SpecialisteUserId = specialiste.Id;

            db.Students.AddRange(
                new Student
                {
                    Code = CollegialStudent1Code,
                    FullName = "تلميذ إعدادي أول",
                    FamilyName = "الأول",
                    Section = CollegialSection,
                    Level = "1AC",
                    SchoolName = "Test School",
                    SchoolYear = CurrentSchoolYear,
                    Status = StudentStatus.Active,
                    RegistrationType = "new",
                    CycleCode = CycleCodes.Collegial,
                },
                new Student
                {
                    Code = CollegialStudent2Code,
                    FullName = "تلميذ إعدادي ثان",
                    FamilyName = "الثاني",
                    Section = CollegialSection,
                    Level = "1AC",
                    SchoolName = "Test School",
                    SchoolYear = CurrentSchoolYear,
                    Status = StudentStatus.Active,
                    RegistrationType = "new",
                    CycleCode = CycleCodes.Collegial,
                },
                new Student
                {
                    Code = QualifiantStudent1Code,
                    FullName = "تلميذ تأهيلي أول",
                    FamilyName = "التأهيلي",
                    Section = QualifiantSection,
                    Level = "2BAC",
                    SchoolName = "Test School",
                    SchoolYear = CurrentSchoolYear,
                    Status = StudentStatus.Active,
                    RegistrationType = "new",
                    CycleCode = CycleCodes.Qualifiant,
                });

            await db.SaveChangesAsync();
        }
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        // Other fixtures can still be using their own temporary databases.
        using (var database = Pencil2.Infrastructure.Encryption.SqliteConnectionFactory.Create(_dbPath))
        {
            SqliteConnection.ClearPool(database);
        }

        DeleteFileIfExists(_dbPath);
        DeleteFileIfExists(_dbPath + "-wal");
        DeleteFileIfExists(_dbPath + "-shm");

        if (Directory.Exists(_stagedUploadsDir))
        {
            Directory.Delete(_stagedUploadsDir, recursive: true);
        }
    }

    private static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
