using Pencil2.Migrator.Schools.Database;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Identifier/secret-policy validation and SQL construction rules for school
/// database provisioning: strict lowercase identifiers, owner/runtime separation,
/// provenance round-trips, and password redaction in every printable command.
/// Synthetic values only.
/// </summary>
public sealed class SchoolDatabaseValidationAndSqlTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static SchoolDatabaseProvisionRequest Request(
        string databaseName = "pencil2_school_demo_a",
        string ownerRoleName = "pencil2_school_demo_a_owner",
        string runtimeRoleName = "pencil2_school_demo_a_app",
        string password = "synthetic-runtime-password-42",
        int connectionLimit = 40,
        Guid? tenantId = null,
        string clusterId = "cluster-test-1",
        string operationId = "op-synthetic-001") =>
        new(
            tenantId ?? TenantId,
            clusterId,
            databaseName,
            ownerRoleName,
            runtimeRoleName,
            operationId,
            password,
            connectionLimit);

    [Theory]
    [InlineData("Pencil2_school")]
    [InlineData("pencil2 school")]
    [InlineData("pencil2-school")]
    [InlineData("pencil2\"school")]
    [InlineData("pencil2'school")]
    [InlineData("1pencil2_school")]
    [InlineData("pencil2$school")]
    [InlineData("postgres")]
    [InlineData("template0")]
    [InlineData("template1")]
    [InlineData("public")]
    public void InvalidDatabaseNamesAreRejected(string databaseName)
    {
        SchoolDatabaseValidationException ex = Assert.Throws<SchoolDatabaseValidationException>(
            () => Request(databaseName: databaseName).Validate());

        Assert.Equal("DatabaseName", ex.Field);
    }

    [Fact]
    public void EmptyAndOverlongIdentifiersAreRejected()
    {
        Assert.Throws<SchoolDatabaseValidationException>(() => Request(databaseName: "").Validate());
        Assert.Throws<SchoolDatabaseValidationException>(
            () => Request(databaseName: new string('a', 64)).Validate());
        Assert.Throws<SchoolDatabaseValidationException>(
            () => Request(ownerRoleName: "postgres").Validate());
        Assert.Throws<SchoolDatabaseValidationException>(
            () => Request(runtimeRoleName: new string('a', 64)).Validate());
    }

    [Fact]
    public void EmptyTenantAndBadTokensAreRejected()
    {
        Assert.Equal(
            "TenantId",
            Assert.Throws<SchoolDatabaseValidationException>(
                () => Request(tenantId: Guid.Empty).Validate()).Field);
        Assert.Equal(
            "ClusterId",
            Assert.Throws<SchoolDatabaseValidationException>(
                () => Request(clusterId: "cluster 1").Validate()).Field);
        Assert.Equal(
            "OperationId",
            Assert.Throws<SchoolDatabaseValidationException>(
                () => Request(operationId: "").Validate()).Field);
    }

    [Fact]
    public void OwnerAndRuntimeRolesMustDiffer()
    {
        SchoolDatabaseValidationException ex = Assert.Throws<SchoolDatabaseValidationException>(
            () => Request(runtimeRoleName: "pencil2_school_demo_a_owner").Validate());

        Assert.Equal("RuntimeRoleName", ex.Field);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("")]
    public void WeakRuntimePasswordsAreRejectedWithoutEchoingTheValue(string password)
    {
        SchoolDatabaseValidationException ex = Assert.Throws<SchoolDatabaseValidationException>(
            () => Request(password: password).Validate());

        Assert.Equal("RuntimeRolePassword", ex.Field);
        if (password.Length > 0)
        {
            Assert.DoesNotContain(password, ex.Message);
            Assert.DoesNotContain(password, ex.ToString());
        }
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(0)]
    [InlineData(100001)]
    public void InvalidConnectionLimitsAreRejected(int limit)
    {
        Assert.Throws<SchoolDatabaseValidationException>(
            () => Request(connectionLimit: limit).Validate());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(40)]
    public void ValidConnectionLimitsPass(int limit) => Request(connectionLimit: limit).Validate();

    [Fact]
    public void DerivedRoleNamesRespectTheIdentifierLimit()
    {
        Assert.Equal(
            "pencil2_school_demo_a_owner",
            SchoolDatabaseIdentifiers.DeriveOwnerRoleName("pencil2_school_demo_a"));
        Assert.Equal(
            "pencil2_school_demo_a_app",
            SchoolDatabaseIdentifiers.DeriveRuntimeRoleName("pencil2_school_demo_a"));
        Assert.Throws<SchoolDatabaseValidationException>(
            () => SchoolDatabaseIdentifiers.DeriveOwnerRoleName(new string('a', 58)));
    }

    [Fact]
    public void RuntimeRoleStatementRedactsPasswordInEveryPrintableForm()
    {
        const string password = "synthetic'pass-word-42";
        SchoolDatabaseProvisionRequest request = Request(password: password);

        SchoolDatabaseStatement statement = SchoolDatabaseSql.CreateRuntimeRole(request);

        // Executable form carries the safely escaped literal ('' = SQL quote)...
        Assert.DoesNotContain("synthetic''pass-word-42", statement.Sql);
        Assert.Contains("SCRAM-SHA-256$", statement.Sql, StringComparison.Ordinal);
        Assert.Equal(statement.RedactedSql, statement.ToString());
        // ...while the printable form carries neither plain nor escaped secret.
        Assert.DoesNotContain(password, statement.RedactedSql);
        Assert.DoesNotContain("synthetic''pass-word-42", statement.RedactedSql);
        Assert.Contains("PASSWORD '***'", statement.RedactedSql);
        Assert.DoesNotContain(password, request.ToString());
    }

    [Fact]
    public void ProvenanceRoundTripsAndRejectsForeignTenants()
    {
        SchoolDatabaseProvisionRequest request = Request();

        Assert.True(SchoolDatabaseSql.DatabaseProvenanceMatches(
            SchoolDatabaseSql.DatabaseProvenance(request), request, out bool present));
        Assert.True(present);
        Assert.False(SchoolDatabaseSql.DatabaseProvenanceMatches(null, request, out bool absent));
        Assert.False(absent);
        Assert.False(SchoolDatabaseSql.DatabaseProvenanceMatches(
            SchoolDatabaseSql.DatabaseProvenance(Request(tenantId: Guid.Parse("22222222-2222-2222-2222-222222222222"))),
            request,
            out _));
        Assert.False(SchoolDatabaseSql.DatabaseProvenanceMatches(
            SchoolDatabaseSql.DatabaseProvenance(Request(clusterId: "cluster-other")),
            request,
            out _));

        Assert.True(SchoolDatabaseSql.RoleProvenanceMatches(
            SchoolDatabaseSql.RoleProvenance(request, SchoolDatabaseSql.OwnerRoleKind),
            request,
            SchoolDatabaseSql.OwnerRoleKind));
        Assert.False(SchoolDatabaseSql.RoleProvenanceMatches(
            SchoolDatabaseSql.RoleProvenance(request, SchoolDatabaseSql.OwnerRoleKind),
            request,
            SchoolDatabaseSql.RuntimeRoleKind));
    }

    [Fact]
    public void QuotingIsDefenseInDepthAndRevokeCoversPublicConnect()
    {
        Assert.Equal("\"weird\"\"name\"", SchoolDatabaseSql.QuoteIdentifier("weird\"name"));
        Assert.Equal("'it''s'", SchoolDatabaseSql.QuoteLiteral("it's"));
        Assert.Equal(
            "REVOKE ALL ON DATABASE \"pencil2_school_demo_a\" FROM PUBLIC",
            SchoolDatabaseSql.RevokePublicOnDatabase(Request()).Sql);
    }

    [Fact]
    public void LockKeyIsStablePerTenantAndDatabase()
    {
        string first = SchoolDatabaseSql.LockKey(Request());
        string again = SchoolDatabaseSql.LockKey(Request());
        string otherTenant = SchoolDatabaseSql.LockKey(
            Request(tenantId: Guid.Parse("22222222-2222-2222-2222-222222222222")));

        Assert.Equal(first, again);
        Assert.NotEqual(first, otherTenant);
        Assert.Contains("pencil2_school_demo_a", first);
    }
}
