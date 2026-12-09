using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

public sealed class PostgresModelAndProviderTests
{
    private const string DummyPostgresConnectionString =
        "Host=localhost;Database=pencil2_model_test;Username=test;Password=test";

    private static readonly string[] CoreTables =
    [
        "students",
        "users",
        "absences",
        "absence_days",
        "grades",
        "audit_log",
        "school_years",
        "school_file_letters",
        "work_certificates",
    ];

    [Fact]
    public async Task PostgresModelCreatesCoreTablesWithoutSqliteArtifacts()
    {
        Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(DummyPostgresConnectionString);
        Assert.Equal(DatabaseProvider.PostgreSql, factory.Provider);

        await using Pencil2DbContext context = factory.CreateDbContext();
        Assert.True(context.Database.IsNpgsql());

        string ddl = context.Database.GenerateCreateScript();
        Assert.False(string.IsNullOrWhiteSpace(ddl));

        foreach (string tableName in CoreTables)
        {
            Assert.Matches($@"(?i)CREATE\s+TABLE\s+""?{Regex.Escape(tableName)}""?\s*\(", ddl);
        }

        Assert.DoesNotContain("typeof(", ddl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COLLATE \"NOCASE\"", ddl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COLLATE NOCASE", ddl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pencil2_nocase", ddl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("is_authoritative = 1", ddl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("is_active IN (0, 1)", ddl, StringComparison.OrdinalIgnoreCase);

        // ADR-0003 baseline retains ISO-8601 UTC millisecond TEXT columns.
        Assert.Matches(@"(?i)""?created_at""?\s+text\b", ddl);
        Assert.Matches(@"(?i)""?updated_at""?\s+text\b", ddl);
        Assert.DoesNotMatch(@"(?i)""?(?:created_at|updated_at)""?\s+timestamp", ddl);
    }

    [Fact]
    public void SqliteFactoryReportsSqliteProvider()
    {
        var factory = new Pencil2DbContextFactory("pencil2-provider-test.db", () => null, encryptionEnabled: false);
        Assert.Equal(DatabaseProvider.Sqlite, factory.Provider);
        Assert.NotEqual(DatabaseProvider.PostgreSql, factory.Provider);
    }

    [Fact]
    public void AdvisoryLockKeysAreDeterministicAndDomainSeparated()
    {
        long yearKey1 = PostgresAdvisoryLocks.ComputeYearLockKey("2025/2026");
        long yearKey2 = PostgresAdvisoryLocks.ComputeYearLockKey("2025/2026");
        long yearKeyTrimmed = PostgresAdvisoryLocks.ComputeYearLockKey("  2025/2026  ");
        long otherYearKey = PostgresAdvisoryLocks.ComputeYearLockKey("2024/2025");

        Assert.Equal(yearKey1, yearKey2);
        Assert.Equal(yearKey1, yearKeyTrimmed);
        Assert.NotEqual(yearKey1, otherYearKey);

        long monthKey1 = PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey("S001", "2025/2026", "2025-10");
        long monthKey2 = PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey("S001", "2025/2026", "2025-10");
        long monthKeyTrimmed = PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey(" S001 ", " 2025/2026 ", " 2025-10 ");
        long otherStudentKey = PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey("S002", "2025/2026", "2025-10");
        long otherAbsenceYearKey = PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey("S001", "2024/2025", "2025-10");
        long otherMonthKey = PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey("S001", "2025/2026", "2025-11");

        Assert.Equal(monthKey1, monthKey2);
        Assert.Equal(monthKey1, monthKeyTrimmed);
        Assert.NotEqual(monthKey1, otherStudentKey);
        Assert.NotEqual(monthKey1, otherAbsenceYearKey);
        Assert.NotEqual(monthKey1, otherMonthKey);

        // Component boundary separation (null-byte delimiter prevents concat collisions).
        long boundaryA = PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey("AB", "2025/2026", "2025-10");
        long boundaryB = PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey("A", "B2025/2026", "2025-10");
        Assert.NotEqual(boundaryA, boundaryB);

        // Domain separation between year locks and absence-month locks.
        Assert.NotEqual(yearKey1, monthKey1);
        Assert.NotEqual(
            PostgresAdvisoryLocks.ComputeYearLockKey("S001\02025/2026\02025-10"),
            monthKey1);
        Assert.NotEqual(
            yearKey1,
            PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey("2025/2026", "2025/2026", "2025-10"));
    }

    [Fact]
    public async Task PostgresLinqPredicatesTranslateCleanlyOffline()
    {
        Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(DummyPostgresConnectionString);
        await using Pencil2DbContext context = factory.CreateDbContext();

        string lowerName = "director";
        string name = "Director";
#pragma warning disable CA1304, CA1311, CA1862
        string userSql = context.Users.AsNoTracking()
            .Where(u => !u.Disabled && (u.Name == name || (u.Email != null && u.Email.ToLower() == lowerName)))
            .ToQueryString();
#pragma warning restore CA1304, CA1311, CA1862
        Assert.Contains("lower(", userSql, StringComparison.OrdinalIgnoreCase);

        string[] normalizedCodes = ["M12345", "M67890"];
#pragma warning disable CA1304, CA1311
        string displayNamesSql = context.Students.AsNoTracking()
            .Where(s => s.SchoolYear == "2025/2026" && normalizedCodes.Contains(s.Code.ToUpper()))
            .ToQueryString();
#pragma warning restore CA1304, CA1311
        Assert.Contains("upper(", displayNamesSql, StringComparison.OrdinalIgnoreCase);

        string ilikeSql = context.Students.AsNoTracking()
            .Where(s => EF.Functions.ILike(s.Code, "%m12%", "\\"))
            .ToQueryString();
        Assert.Contains("ILIKE", ilikeSql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PostgresConnectionStringHelperAppliesDefaultsAndPreservesExplicitOverrides()
    {
        string defaultBuilt = PostgresConnectionStringHelper.BuildConnectionString(DummyPostgresConnectionString);
        var defaultParsed = new NpgsqlConnectionStringBuilder(defaultBuilt);
        Assert.Equal(PostgresConnectionStringHelper.DefaultMaxPoolSize, defaultParsed.MaxPoolSize);
        Assert.Equal(PostgresConnectionStringHelper.DefaultCommandTimeoutSeconds, defaultParsed.CommandTimeout);
        Assert.Equal(PostgresConnectionStringHelper.DefaultConnectionTimeoutSeconds, defaultParsed.Timeout);

        string overriddenBuilt = PostgresConnectionStringHelper.BuildConnectionString(
            DummyPostgresConnectionString,
            maxPoolSize: 7,
            commandTimeoutSeconds: 45);
        var overriddenParsed = new NpgsqlConnectionStringBuilder(overriddenBuilt);
        Assert.Equal(7, overriddenParsed.MaxPoolSize);
        Assert.Equal(45, overriddenParsed.CommandTimeout);

        string explicitInput = DummyPostgresConnectionString + ";Maximum Pool Size=12;Command Timeout=60;Timeout=25";
        string preservedBuilt = PostgresConnectionStringHelper.BuildConnectionString(
            explicitInput,
            maxPoolSize: 7,
            commandTimeoutSeconds: 45);
        var preservedParsed = new NpgsqlConnectionStringBuilder(preservedBuilt);
        Assert.Equal(12, preservedParsed.MaxPoolSize);
        Assert.Equal(60, preservedParsed.CommandTimeout);
        Assert.Equal(25, preservedParsed.Timeout);
    }

    [Fact]
    public void AddPencil2PostgreSqlDataPassesDiScopeValidationWithScopedHostCurrentUser()
    {
        var services = new ServiceCollection();
        // Simulate a host registering a scoped ICurrentUser before/alongside AddPencil2PostgreSqlData.
        services.AddScoped<ICurrentUser>(_ => new StubCurrentUser(99, "scoped-host-user"));
        services.AddPencil2PostgreSqlData(DummyPostgresConnectionString, maxPoolSize: 8);

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
        });

        IDbContextFactory<Pencil2DbContext> factory = provider.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        AmbientCurrentUser ambient = provider.GetRequiredService<AmbientCurrentUser>();

        using (ambient.BeginScope(new StubCurrentUser(10, "actor-one")))
        using (Pencil2DbContext db1 = factory.CreateDbContext())
        {
            Assert.Equal(10L, db1.CurrentUser.UserId);
        }

        using (ambient.BeginScope(new StubCurrentUser(20, "actor-two")))
        using (Pencil2DbContext db2 = factory.CreateDbContext())
        {
            Assert.Equal(20L, db2.CurrentUser.UserId);
        }
    }

    private sealed class StubCurrentUser(long id, string name) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => name;
    }
}
