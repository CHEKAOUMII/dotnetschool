// Builds the production DI container on a throw-away data directory and provisions it
// exactly like the real app start path: first-run admin + recovery key (or DPAPI unlock
// on a reused dir), EF migrations, lookup seeding, login, AppSession.InitializeAfterLogin,
// stage-rule seeding and page-role override cache load. Then seeds realistic data.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.App.Common.Session;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;

namespace NavPerf;

internal sealed class HarnessHost : IDisposable
{
    private HarnessHost()
    {
    }

    public required string DataDir { get; init; }

    public required string DbPath { get; init; }

    public required ServiceProvider Services { get; init; }

    public required OpenCounter OpenCounter { get; init; }

    public required ResultStore Results { get; init; }

    public required string SchoolYear { get; init; }

    public required string CycleCode { get; init; }

    public required string SampleStudentCode { get; init; }

    public required bool ReusedDatabase { get; init; }

    public IDbContextFactory<Pencil2DbContext> Factory =>
        Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();

    public static async Task<HarnessHost> CreateAsync(Options options, HarnessLog log)
    {
        SqliteConnectionFactory.EnsureInitialized();
        SqliteConnectionFactory.AssertCipherProvider();
        log.Info("SQLCipher provider verified");

        string dataDir = options.DataDir;
        string dbPath = Path.Combine(dataDir, "pencil2.db");
        bool reuse = File.Exists(dbPath) && !options.FreshDb;
        if (!reuse && Directory.Exists(dataDir))
        {
            try
            {
                Directory.Delete(dataDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Info("data dir cleanup failed (continuing): " + ex.Message);
            }
        }

        Directory.CreateDirectory(dataDir);
        log.Info(reuse ? "reusing existing database " + dbPath : "fresh database " + dbPath);

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DbPath"] = dbPath,
                ["Encryption:Enabled"] = "true",
                ["Backup:Keep"] = "2",
            })
            .Build();

        OpenCounter counter = new();
        ServiceCollection services = new();
        AppHostFactory.ConfigureServices(services, configuration);
        // The production restart hook relaunches the process; the harness must never do that.
        services.AddSingleton<IAppRestart>(new NoopAppRestart());

        // Replace only the context-factory registration so the harness can count EF
        // connection opens (the keyProvider delegate runs once per interceptor apply).
        // The replacement constructs the exact production Pencil2DbContextFactory.
        services.RemoveAll<IDbContextFactory<Pencil2DbContext>>();
        services.AddSingleton<IDbContextFactory<Pencil2DbContext>>(sp =>
        {
            DatabaseKeySource keySource = sp.GetRequiredService<DatabaseKeySource>();
            ISchoolCalendar? calendar = sp.GetService<ISchoolCalendar>();
            return new Pencil2DbContextFactory(
                dbPath,
                () =>
                {
                    counter.EfConnectionOpens.Increment();
                    return keySource.Key;
                },
                encryptionEnabled: true,
                clock: sp.GetService<TimeProvider>(),
                currentUser: sp.GetService<ICurrentUser>(),
                snapshotAccessor: calendar is null ? null : () => calendar.Snapshot);
        });

        ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        try
        {
            ResultStore results = new();
            results.Label = options.Label;
            results.BuildConfiguration =
#if DEBUG
                "Debug";
#else
                "Release";
#endif
            System.Diagnostics.Stopwatch provisioning = System.Diagnostics.Stopwatch.StartNew();
            StartupCoordinator startup = provider.GetRequiredService<StartupCoordinator>();
            DatabaseKeyManager keys = provider.GetRequiredService<DatabaseKeyManager>();
            DatabaseKeySource keySource = provider.GetRequiredService<DatabaseKeySource>();
            DatabaseLifecycle lifecycle = provider.GetRequiredService<DatabaseLifecycle>();
            const string adminName = SyntheticLogin.UserName;
            const string adminEmail = SyntheticLogin.Email;
            const string adminPassword = SyntheticLogin.Password;
            string provisioningSummary;

            if (!reuse)
            {
                // Mirrors App.OnStartup first-run path, except that
                // -- the recovery-key generate/confirm round trip is skipped (it only protects the
                //    password/recovery unlock paths, which the harness does not exercise), and
                // -- DatabaseKeyManager.SetPasswordOwner is skipped: its Save() uses File.Replace on
                //    the existing key file, which the Windows file sandbox denies. DPAPI unlock
                //    (used on reuse) does not need the password-owner slot.
                log.Info("first-run setup: initialize DB key + encrypted schema + lookups + admin");
                string recoveryKey = keys.Initialize(adminPassword);
                log.Info("db key initialized (recovery key length " + recoveryKey.Length + ", not persisted in harness)");
                keySource.ProvisionFrom(keys.UnlockWithDpapi);
                await startup.MigrateAsync();
                await startup.SeedLookupsAsync();
                // Synthetic first account in a freshly created benchmark database.
                await using Pencil2DbContext seed = await provider
                    .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
                var account = new UserAccount
                {
                    Name = adminName,
                    FullName = adminName,
                    Email = adminEmail,
                    Role = Roles.Directeur,
                    PasswordHash = provider.GetRequiredService<IPasswordHasher>().Hash(adminPassword),
                };
                seed.Users.Add(account);
                await seed.SaveChangesAsync();
                long adminId = account.Id;
                lifecycle.MarkOpen();
                log.Info("admin user created: id=" + adminId + " (key password-owner slot not promoted, see comment)");
                provisioningSummary = "fresh db: key init + migrate + lookup seed + admin + LoginService";
            }
            else
            {
                log.Info("existing db: DPAPI unlock + migrate");
                keySource.ProvisionFrom(keys.UnlockWithDpapi);
                await startup.MigrateAsync();
                await startup.SeedLookupsAsync();
                lifecycle.MarkOpen();
                provisioningSummary = "reused db: DPAPI unlock + migrate + lookup seed + LoginService";
            }

            LoginResult login = await provider.GetRequiredService<LoginService>()
                .LoginAsync(adminName, adminPassword);
            if (!login.Succeeded)
            {
                throw new InvalidOperationException("admin login failed: " + login.ErrorCode);
            }

            log.Info($"signed in as {login.User?.Name} ({login.User?.Role})");

            AppSession session = provider.GetRequiredService<AppSession>();
            await session.InitializeAfterLoginAsync();
            await startup.EnsureYearRulesAsync();
            await provider.GetRequiredService<PageRegistry>().LoadOverridesAsync();

            ISchoolYearProvider yearProvider = provider.GetRequiredService<ISchoolYearProvider>();
            string year = await yearProvider.GetActiveAsync()
                ?? AppSession.ComputeCurrentAcademicYear(TimeProvider.System);
            string cycle = session.ActiveCycle ?? CycleCodes.Collegial;
            log.Info($"session ready: year={year} cycle={cycle} role={session.User?.Role}");

            int studentCount = options.SkipSeed
                ? 0
                : (reuse ? 0 : options.Students);
            if (!options.SkipSeed && !reuse)
            {
                results.SeedSummary = await Seeding.SeedAsync(
                    provider, counter, year, cycle, options.Students, log);
            }
            else
            {
                results.SeedSummary = reuse
                    ? "reused database (no reseed)"
                    : "seed skipped (--skip-seed)";
            }

            string sampleStudentCode;
            await using (Pencil2DbContext db = provider.GetRequiredService<IDbContextFactory<Pencil2DbContext>>()
                .CreateDbContext())
            {
                sampleStudentCode = await db.Students.AsNoTracking()
                    .OrderBy(s => s.Id)
                    .Select(s => s.Code)
                    .FirstOrDefaultAsync() ?? string.Empty;
                int stored = await db.Students.CountAsync();
                log.Info($"db students={stored} sampleCode={sampleStudentCode}");
            }

            provisioning.Stop();
            results.ProvisioningLog = provisioningSummary
                + $" in {provisioning.Elapsed.TotalSeconds:F1}s; students seeded={studentCount}";
            results.Metadata["db"] = dbPath;
            results.Metadata["year"] = year;
            results.Metadata["cycle"] = cycle;
            results.Metadata["provisioning"] = results.ProvisioningLog;

            return new HarnessHost
            {
                DataDir = dataDir,
                DbPath = dbPath,
                Services = provider,
                OpenCounter = counter,
                Results = results,
                SchoolYear = year,
                CycleCode = cycle,
                SampleStudentCode = sampleStudentCode,
                ReusedDatabase = reuse,
            };
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    public byte[]? GetKeyCopy() => Services.GetRequiredService<DatabaseKeySource>().Key;

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        catch
        {
            // best effort
        }

        Services.Dispose();
    }
}
