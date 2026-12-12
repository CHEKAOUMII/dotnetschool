using Pencil2.Migrator;
using Xunit;

namespace Pencil2.Migrator.Tests;

public sealed class AccountPreflightTests
{
    [Theory]
    [InlineData("admin", "directeur")]
    [InlineData("principal", "directeur")]
    [InlineData("director", "directeur")]
    [InlineData("staff", "directeur")]
    [InlineData("supervisor", "censeur")]
    [InlineData("external-guardian", "surveillant")]
    [InlineData("internal-guardian", "surveillant")]
    [InlineData("educational-specialist", "specialiste")]
    [InlineData("social-specialist", "specialiste")]
    [InlineData("teacher", "specialiste")]
    [InlineData("admin-assistant", "specialiste")]
    [InlineData("viewer", "specialiste")]
    [InlineData("directeur", "directeur")]
    [InlineData("censeur", "censeur")]
    [InlineData("surveillant", "surveillant")]
    [InlineData("specialiste", "specialiste")]
    [InlineData("  Admin  ", "directeur")]
    [InlineData("PRINCIPAL", "directeur")]
    [InlineData(" External-Guardian ", "surveillant")]
    [InlineData("TEACHER", "specialiste")]
    public void MapRoleCoversEveryLegacyAndCanonicalValue(string stored, string expected)
    {
        Assert.Equal(expected, AccountPreflightRules.MapRole(stored));
    }

    [Theory]
    [InlineData("developer")]
    [InlineData("superuser")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void MapRoleRejectsUnknownBlankAndDeveloper(string? stored)
    {
        Assert.Null(AccountPreflightRules.MapRole(stored));
    }

    [Fact]
    public void EmptyUsersTablePassesAndWarnsAboutProvisioning()
    {
        (IReadOnlyList<string> problems, IReadOnlyList<string> warnings) =
            AccountPreflightRules.Evaluate(Counts(total: 0, activeDirecteurs: 0));

        Assert.Empty(problems);
        Assert.Contains(warnings, w => w.Contains("empty", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingUsersTableOrColumnsBlock()
    {
        Assert.NotEmpty(AccountPreflightRules.Evaluate(
            Counts(total: 0, activeDirecteurs: 0, usersPresent: false)).Problems);
        Assert.NotEmpty(AccountPreflightRules.Evaluate(
            Counts(total: 3, activeDirecteurs: 1, hasColumns: false)).Problems);
    }

    [Fact]
    public void UnknownRolesCollisionsAndBlankUsernamesBlock()
    {
        Assert.Contains(
            AccountPreflightRules.Evaluate(Counts(total: 4, activeDirecteurs: 1, unknown: 2)).Problems,
            p => p.Contains("unknown stored role", StringComparison.Ordinal));
        Assert.Contains(
            AccountPreflightRules.Evaluate(Counts(total: 4, activeDirecteurs: 1, collisions: 1, collisionUsers: 2)).Problems,
            p => p.Contains("sign-in identifier", StringComparison.Ordinal));
        Assert.Contains(
            AccountPreflightRules.Evaluate(Counts(total: 4, activeDirecteurs: 1, blankNames: 1)).Problems,
            p => p.Contains("blank username", StringComparison.Ordinal));
    }

    [Fact]
    public void PopulatedDatabaseWithoutActiveDirecteurBlocks()
    {
        (IReadOnlyList<string> problems, _) =
            AccountPreflightRules.Evaluate(Counts(total: 2, activeDirecteurs: 0));

        Assert.Contains(problems, p => p.Contains("no active Directeur", StringComparison.Ordinal));
    }

    [Fact]
    public void ReviewWarningsCoverStaffInternalGuardiansRetiredAndRetainedRows()
    {
        Dictionary<string, long> byRole = ZeroRoles();
        byRole["staff"] = 2;
        byRole["internal-guardian"] = 1;
        byRole["teacher"] = 3;
        AccountPreflightCounts counts = Counts(
            total: 8,
            activeDirecteurs: 1,
            byRole: byRole,
            retired: 3,
            pageRows: 4,
            cycleRows: 5,
            cycleUsers: 2,
            sessionRows: 7);

        (IReadOnlyList<string> problems, IReadOnlyList<string> warnings) =
            AccountPreflightRules.Evaluate(counts);

        Assert.Empty(problems);
        Assert.Contains(warnings, w => w.Contains("legacy staff", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("internal-guardian", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("placeholder", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("page_role_access", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("user_cycle_access", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("invalidated", StringComparison.Ordinal));
    }

    [Fact]
    public void FourSchoolRolesMigrationRegistersColumnsConstraintAndSqlOperations()
    {
        SchemaOperationSet set = DesignTimeMigrations.Load();

        Assert.True(set.Unsupported is null, set.Unsupported);
        string migrationId = Assert.Single(
            set.MigrationIds,
            id => id.EndsWith("_0007_FourSchoolRoles", StringComparison.Ordinal));
        Assert.Equal(SqlMigrationCatalog.FourSchoolRolesMigration, migrationId);
        // preflight Sql + 2 AddColumn + data rewrite Sql + AddCheckConstraint + session Sql.
        Assert.Equal(6, set.UpOperationCounts[migrationId]);

        HashSet<SchemaObject> objects = set.ObjectsByMigration[migrationId];
        Assert.Contains(objects, obj =>
            obj.Kind == SchemaObjectKind.Column && obj.Name == "full_name" && obj.Table == "users");
        Assert.Contains(objects, obj =>
            obj.Kind == SchemaObjectKind.Column && obj.Name == "revision" && obj.Table == "users");
        Assert.Contains(objects, obj =>
            obj.Kind == SchemaObjectKind.Constraint && obj.Name == "CK_users_role" && obj.Table == "users");
    }

    [Fact]
    public void AccountPreflightArgumentsDefaultAndAcceptReadOnlyOptions()
    {
        Assert.True(AccountPreflightArguments.TryParse([], out AccountPreflightArguments? defaults, out string? error));
        Assert.Null(error);
        Assert.Equal(AccountPreflightArguments.DefaultPostgresEnvironment, defaults!.PostgresEnvironment);
        Assert.Null(defaults.ReportOut);

        Assert.True(AccountPreflightArguments.TryParse(
            ["--postgres-env", "PENCIL2_SCHEMA_CS", "--report-out", "preflight.json"],
            out AccountPreflightArguments? parsed,
            out error));
        Assert.Null(error);
        Assert.Equal("PENCIL2_SCHEMA_CS", parsed!.PostgresEnvironment);
        Assert.Equal("preflight.json", parsed.ReportOut);
    }

    [Theory]
    [InlineData("--sqlite", "school.db")]
    [InlineData("--dry-run")]
    [InlineData("--truncate-target")]
    [InlineData("--unknown")]
    [InlineData("--postgres-env")]
    public void AccountPreflightArgumentsRejectWriteAndUnknownOptions(params string[] args)
    {
        Assert.False(AccountPreflightArguments.TryParse(args, out _, out string? error));
        Assert.NotNull(error);
    }

    private static Dictionary<string, long> ZeroRoles()
    {
        Dictionary<string, long> byRole = new(StringComparer.Ordinal);
        foreach (string role in AccountPreflightRules.KnownCurrentRoles)
        {
            byRole[role] = 0;
        }

        return byRole;
    }

    private static AccountPreflightCounts Counts(
        long total,
        long activeDirecteurs,
        bool usersPresent = true,
        bool hasColumns = true,
        Dictionary<string, long>? byRole = null,
        long unknown = 0,
        long blankNames = 0,
        long collisions = 0,
        long collisionUsers = 0,
        long retired = 0,
        long pageRows = 0,
        long cycleRows = 0,
        long cycleUsers = 0,
        long sessionRows = 0) =>
        new(
            UsersTablePresent: usersPresent,
            HasRequiredAccountColumns: hasColumns,
            AlreadyMigrated: false,
            TotalUsers: total,
            UsersByCurrentRole: byRole ?? ZeroRoles(),
            UnknownRoleUsers: unknown,
            DistinctUnknownRoles: unknown,
            BlankUsernames: blankNames,
            BlankEmails: 0,
            IdentifierCollisionPairs: collisions,
            IdentifierCollisionUsers: collisionUsers,
            ResultingDirecteurs: activeDirecteurs,
            ResultingActiveDirecteurs: activeDirecteurs,
            DisabledUsers: 0,
            RetiredPlaceholderUsers: retired,
            PageRoleAccessRows: pageRows,
            UserCycleAccessRows: cycleRows,
            UsersWithCycleAccess: cycleUsers,
            ServerSessionsTablePresent: sessionRows > 0,
            ServerSessionRows: sessionRows);
}
