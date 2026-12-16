using System.Text.RegularExpressions;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Synthetic tests for the director feature-table grant matrix and the
/// opt-in grants command: the matrix must exactly cover the tables the
/// embedded schema SQL creates, history tables stay append-only for
/// every role (owner included), the entitlement reader is read-only
/// apart from the school-session binding store wired to it, and role
/// configuration fails closed before any database is touched. No
/// PostgreSQL is involved.
/// </summary>
public sealed class DirectorLicenseFeatureGrantsTests
{
    private static readonly DirectorFeatureRoleNames SyntheticRoles = new(
        "synth_identity", "synth_owner", "synth_entitlements", "synth_reports");

    private static readonly string[] SelectOnly = ["SELECT"];

    private static HashSet<string> PrivilegesOf(DirectorFeatureRoleKind role, string table) =>
        DirectorFeatureGrantMatrix.Grants
            .Where(g => g.Role == role && string.Equals(g.Table, table, StringComparison.Ordinal))
            .SelectMany(g => g.Privileges.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> SchemaTables()
    {
        var pattern = new Regex(
            @"create\s+table\s+if\s+not\s+exists\s+director\.([a-z_]+)",
            RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(5));
        var tables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in DirectorRegistryCommand.LoadSteps())
        {
            foreach (Match match in pattern.Matches(step.Sql))
            {
                tables.Add(match.Groups[1].Value);
            }
        }

        return tables;
    }

    [Fact]
    public void MatrixCoversExactlyTheSchemaTables()
    {
        HashSet<string> schemaTables = SchemaTables();

        Assert.Equal(41, schemaTables.Count);
        Assert.Equal(schemaTables.OrderBy(static t => t, StringComparer.Ordinal),
            DirectorFeatureGrantMatrix.Tables.OrderBy(static t => t, StringComparer.Ordinal));
        Assert.All(DirectorFeatureGrantMatrix.Grants,
            grant => Assert.Contains(grant.Table, DirectorFeatureGrantMatrix.Tables));
    }

    [Fact]
    public void GrantsUseOnlyLeastPrivilegeTablePrivileges()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "SELECT", "INSERT", "UPDATE", "DELETE" };

        Assert.All(DirectorFeatureGrantMatrix.Grants, grant =>
        {
            HashSet<string> privileges = grant.Privileges
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.Ordinal);
            Assert.NotEmpty(privileges);
            Assert.True(allowed.IsSupersetOf(privileges));
            Assert.DoesNotContain("TRUNCATE", grant.Privileges, StringComparison.Ordinal);
            Assert.DoesNotContain("WITH GRANT OPTION", grant.Privileges, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void HistoryTablesAreAppendOnlyForEveryRole()
    {
        foreach (string table in DirectorFeatureGrantMatrix.AppendOnlyTables)
        {
            foreach (DirectorFeatureRoleKind role in DirectorFeatureGrantMatrix.RoleKinds)
            {
                HashSet<string> privileges = PrivilegesOf(role, table);
                Assert.DoesNotContain("UPDATE", privileges);
                Assert.DoesNotContain("DELETE", privileges);
            }
        }

        // The owner appends licence/ledger history; it can never modify it.
        Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "SELECT", "INSERT" },
            PrivilegesOf(DirectorFeatureRoleKind.Owner, "license_ledger"));
        Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "INSERT" },
            PrivilegesOf(DirectorFeatureRoleKind.Owner, "events"));
        Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "INSERT" },
            PrivilegesOf(DirectorFeatureRoleKind.Owner, "subscription_request_events"));
        Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "INSERT" },
            PrivilegesOf(DirectorFeatureRoleKind.Owner, "archive_events"));

        // The cutover rollover marker is written only by the schema-owner
        // connection; no runtime role receives anything on it.
        foreach (DirectorFeatureRoleKind role in DirectorFeatureGrantMatrix.RoleKinds)
        {
            Assert.Empty(PrivilegesOf(role, "entitlement_rollovers"));
        }
    }

    [Fact]
    public void EntitlementReaderIsReadOnly()
    {
        foreach (string table in DirectorFeatureGrantMatrix.Tables)
        {
            HashSet<string> privileges = PrivilegesOf(DirectorFeatureRoleKind.Entitlements, table);


            Assert.True(
                privileges.Count == 0 || privileges.SetEquals(SelectOnly),
                $"Entitlement reader holds {string.Join(",", privileges)} on {table}.");
        }
    }

    [Fact]
    public void ReportsRoleIsReadOnlyAndNeverSeesAccounts()
    {
        foreach (string table in DirectorFeatureGrantMatrix.Tables)
        {
            HashSet<string> privileges = PrivilegesOf(DirectorFeatureRoleKind.Reports, table);
            Assert.True(
                privileges.Count == 0 || privileges.SetEquals(SelectOnly),
                $"Reports role holds {string.Join(",", privileges)} on {table}.");
        }

        Assert.Empty(PrivilegesOf(DirectorFeatureRoleKind.Reports, "accounts"));
        Assert.Empty(PrivilegesOf(DirectorFeatureRoleKind.Reports, "owner_accounts"));
        Assert.Empty(PrivilegesOf(DirectorFeatureRoleKind.Reports, "events"));
        Assert.Empty(PrivilegesOf(DirectorFeatureRoleKind.Reports, "outbox"));
    }

    [Fact]
    public void OnlyTheIdentityBindingStoreMayDelete()
    {
        foreach (DirectorFeatureGrant grant in DirectorFeatureGrantMatrix.Grants)
        {
            bool deletes = grant.Privileges.Split(',', StringSplitOptions.TrimEntries)
                .Contains("DELETE", StringComparer.Ordinal);
            Assert.True(
                !deletes || (grant.Role == DirectorFeatureRoleKind.Identity
                    && string.Equals(grant.Table, "school_session_bindings", StringComparison.Ordinal)),
                $"{grant.Role} deletes on {grant.Table}.");
        }
    }

    [Fact]
    public void IdentityAndOwnerStayInsideTheirTableFamilies()
    {
        // Personal identity tables are never visible to the owner role, and
        // platform-owner authentication tables are never visible to identity.
        foreach (string table in new[] { "director_sessions", "contact_challenges", "director_devices", "identity_rate_limits" })
        {
            Assert.Empty(PrivilegesOf(DirectorFeatureRoleKind.Owner, table));
        }

        foreach (string table in new[] { "owner_accounts", "owner_sessions", "owner_decision_challenges", "owner_recovery_challenges", "owner_auth_attempts" })
        {
            Assert.Empty(PrivilegesOf(DirectorFeatureRoleKind.Identity, table));
        }
    }

    [Fact]
    public void MigratorAdminOnlyTablesReceiveNoRuntimeGrant()
    {
        foreach (DirectorFeatureRoleKind role in DirectorFeatureGrantMatrix.RoleKinds)
        {
            Assert.Empty(PrivilegesOf(role, "provisioning_steps"));
            if (role == DirectorFeatureRoleKind.Owner)
            {
                Assert.Equal(SelectOnly, PrivilegesOf(role, "entitlement_sources"));
                Assert.True(PrivilegesOf(role, "trial_destination_approvals").SetEquals(["SELECT", "INSERT"]));
            }
            else if (role != DirectorFeatureRoleKind.Entitlements)
            {
                Assert.Empty(PrivilegesOf(role, "entitlement_sources"));
            }
        }
    }

    [Fact]
    public void BuildStatementsConvergesWithOnlyLegacyBalanceReadAndNoDdl()
    {
        IReadOnlyList<string> statements = DirectorFeatureGrantsCommand.BuildStatements(SyntheticRoles);
        string sql = string.Join("\n", statements);

        Assert.Equal(statements, DirectorFeatureGrantsCommand.BuildStatements(SyntheticRoles));

        Assert.Equal(4, statements.Count(s => s.StartsWith("GRANT USAGE ON SCHEMA director", StringComparison.Ordinal)));
        Assert.Equal(4, statements.Count(s => s.StartsWith("REVOKE ALL ON SCHEMA director", StringComparison.Ordinal)));
        Assert.Equal(DirectorFeatureGrantMatrix.Tables.Count,
            statements.Count(s => s.EndsWith("FROM PUBLIC", StringComparison.Ordinal)));

        string legacyRead = Assert.Single(statements, s => s.Contains("registry.", StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith("GRANT SELECT (tenant_id, stored_state,", legacyRead, StringComparison.Ordinal);
        Assert.EndsWith("ON registry.tenant_subscriptions TO " +
            DirectorFeatureGrantsCommand.QuoteIdentifier(SyntheticRoles[DirectorFeatureRoleKind.Entitlements]), legacyRead, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(sql, @"\b(CREATE|DROP|ALTER|TRUNCATE)\b", RegexOptions.IgnoreCase));
        Assert.DoesNotContain("WITH GRANT OPTION", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"synth_identity\"", sql, StringComparison.Ordinal);
        Assert.Contains("GRANT SELECT, INSERT ON director.\"license_ledger\" TO \"synth_owner\"", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT SELECT, INSERT, UPDATE ON director.\"license_ledger\"", sql, StringComparison.Ordinal);
        Assert.Contains("GRANT SELECT ON director.\"school_profiles\" TO \"synth_reports\"", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("synth_identity", true)]
    [InlineData("_role1", true)]
    [InlineData("a.b-c$d", true)]
    [InlineData("", false)]
    [InlineData("1role", false)]
    [InlineData("has space", false)]
    [InlineData("semi;colon", false)]
    [InlineData("quote\"role", false)]
    [InlineData("role\nnewline", false)]
    public void IsValidRoleNameAcceptsOnlyPlainIdentifiers(string? name, bool expected) =>
        Assert.Equal(expected, DirectorFeatureGrantsCommand.IsValidRoleName(name));

    [Fact]
    public void IsValidRoleNameRejectsOverlongAndNullNames()
    {
        Assert.False(DirectorFeatureGrantsCommand.IsValidRoleName(new string('a', 64)));
        Assert.True(DirectorFeatureGrantsCommand.IsValidRoleName(new string('a', 63)));
        Assert.False(DirectorFeatureGrantsCommand.IsValidRoleName(null));
    }

    [Fact]
    public void QuoteIdentifierEscapesEmbeddedQuotes() =>
        Assert.Equal("\"a\"\"b\"", DirectorFeatureGrantsCommand.QuoteIdentifier("a\"b"));

    [Fact]
    public void TryParseArgsRequiresExactlyPostgresEnv()
    {
        Assert.False(DirectorFeatureGrantsCommand.TryParseArgs([], out _, out _));
        Assert.False(DirectorFeatureGrantsCommand.TryParseArgs(["--postgres-env"], out _, out _));
        Assert.True(DirectorFeatureGrantsCommand.TryParseArgs(["--postgres-env", "VAR"], out string variable, out _));
        Assert.Equal("VAR", variable);
        Assert.False(DirectorFeatureGrantsCommand.TryParseArgs(["--postgres-env", "VAR=secret"], out _, out _));
        Assert.False(DirectorFeatureGrantsCommand.TryParseArgs(["--postgres-env", "VAR", "extra"], out _, out _));
        Assert.False(DirectorFeatureGrantsCommand.TryParseArgs(["--other", "VAR"], out _, out _));
        Assert.False(DirectorFeatureGrantsCommand.TryParseArgs(null, out _, out _));
    }

    [Fact]
    public void TryReadRoleNamesRejectsMissingInvalidAndCollidingRoles()
    {
        var values = new Dictionary<string, string?>
        {
            [DirectorFeatureGrantsCommand.IdentityRoleEnvironmentVariable] = "synth_identity",
            [DirectorFeatureGrantsCommand.OwnerRoleEnvironmentVariable] = "synth_owner",
            [DirectorFeatureGrantsCommand.EntitlementReaderRoleEnvironmentVariable] = "synth_entitlements",
            [DirectorFeatureGrantsCommand.ReportsRoleEnvironmentVariable] = "synth_reports",
        };
        string? Get(string name) => values.TryGetValue(name, out string? value) ? value : null;

        Assert.True(DirectorFeatureGrantsCommand.TryReadRoleNames(Get, out DirectorFeatureRoleNames? roles, out _));
        Assert.NotNull(roles);
        Assert.Equal("synth_identity", roles!.Identity);

        values[DirectorFeatureGrantsCommand.ReportsRoleEnvironmentVariable] = "   ";
        Assert.False(DirectorFeatureGrantsCommand.TryReadRoleNames(Get, out _, out string? missingError));
        Assert.Contains("REPORTS", missingError, StringComparison.Ordinal);

        values[DirectorFeatureGrantsCommand.ReportsRoleEnvironmentVariable] = "bad name";
        Assert.False(DirectorFeatureGrantsCommand.TryReadRoleNames(Get, out _, out string? invalidError));
        Assert.Contains("REPORTS", invalidError, StringComparison.Ordinal);

        values[DirectorFeatureGrantsCommand.ReportsRoleEnvironmentVariable] = "SYNTH_OWNER";
        Assert.False(DirectorFeatureGrantsCommand.TryReadRoleNames(Get, out _, out string? collisionError));
        Assert.Contains("distinct", collisionError, StringComparison.OrdinalIgnoreCase);
    }

    private static DirectorFeatureRoleAttributes CleanAttributes() => new(
        Exists: true,
        IsSuperUser: false,
        CanCreateRoles: false,
        CanCreateDatabases: false,
        CanReplicate: false,
        BypassRls: false,
        HasPrivilegedOrDangerousAncestor: false,
        OwnsDirectorObjects: false,
        IsConnectionUser: false);

    [Fact]
    public void ValidateRoleAttributesFailsClosedOnEveryPrivilegeFact()
    {
        Assert.Null(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes()));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes() with { Exists = false }));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes() with { IsSuperUser = true }));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes() with { CanCreateRoles = true }));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes() with { CanCreateDatabases = true }));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes() with { CanReplicate = true }));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes() with { BypassRls = true }));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(
            CleanAttributes() with { HasPrivilegedOrDangerousAncestor = true }));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes() with { OwnsDirectorObjects = true }));
        Assert.NotNull(DirectorFeatureGrantsCommand.ValidateRoleAttributes(CleanAttributes() with { IsConnectionUser = true }));
    }

    [Fact]
    public async Task RunAsyncRejectsBadArgumentsWithoutTouchingDatabase()
    {
        Assert.Equal(2, await DirectorFeatureGrantsCommand.RunAsync([]));
        Assert.Equal(2, await DirectorFeatureGrantsCommand.RunAsync(["--postgres-env"]));
        Assert.Equal(2, await DirectorFeatureGrantsCommand.RunAsync(["--postgres-env", "A=B"]));
        Assert.Equal(2, await DirectorFeatureGrantsCommand.RunAsync(["--postgres-env", "VAR", "extra"]));
    }

    [Fact]
    public async Task RunAsyncRefusesWhenRoleVariablesAreMissing()
    {
        string[] variables =
        [
            DirectorFeatureGrantsCommand.IdentityRoleEnvironmentVariable,
            DirectorFeatureGrantsCommand.OwnerRoleEnvironmentVariable,
            DirectorFeatureGrantsCommand.EntitlementReaderRoleEnvironmentVariable,
            DirectorFeatureGrantsCommand.ReportsRoleEnvironmentVariable,
        ];
        var saved = variables.ToDictionary(static v => v, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
        try
        {
            foreach (string variable in variables)
            {
                Environment.SetEnvironmentVariable(variable, null);
            }

            Assert.Equal(2, await DirectorFeatureGrantsCommand.RunAsync(
                ["--postgres-env", "PENCIL2_SYNTHETIC_GRANTS_TEST_CS"]));
        }
        finally
        {
            foreach ((string variable, string? value) in saved)
            {
                Environment.SetEnvironmentVariable(variable, value);
            }
        }
    }

    [Fact]
    public async Task RunAsyncRefusesWhenPostgresVariableIsEmpty()
    {
        var values = new Dictionary<string, string?>
        {
            [DirectorFeatureGrantsCommand.IdentityRoleEnvironmentVariable] = "synth_identity",
            [DirectorFeatureGrantsCommand.OwnerRoleEnvironmentVariable] = "synth_owner",
            [DirectorFeatureGrantsCommand.EntitlementReaderRoleEnvironmentVariable] = "synth_entitlements",
            [DirectorFeatureGrantsCommand.ReportsRoleEnvironmentVariable] = "synth_reports",
            ["PENCIL2_SYNTHETIC_GRANTS_TEST_CS"] = null,
        };
        var saved = values.Keys.ToDictionary(static v => v, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
        try
        {
            foreach ((string variable, string? value) in values)
            {
                Environment.SetEnvironmentVariable(variable, value);
            }

            Assert.Equal(2, await DirectorFeatureGrantsCommand.RunAsync(
                ["--postgres-env", "PENCIL2_SYNTHETIC_GRANTS_TEST_CS"]));
        }
        finally
        {
            foreach ((string variable, string? value) in saved)
            {
                Environment.SetEnvironmentVariable(variable, value);
            }
        }
    }
}
