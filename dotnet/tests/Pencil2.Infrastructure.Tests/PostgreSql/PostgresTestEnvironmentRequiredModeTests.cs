using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

/// <summary>
/// DB-04 verification prerequisite: in required mode the synthetic PostgreSQL
/// fixture must fail explicitly when no connection string is configured or when
/// the server is not PostgreSQL 19, instead of letting live tests return early
/// and pass silently (see <see cref="PostgresLiveIntegrationTests"/>).
/// The pure decision helpers are tested offline; the live test only executes
/// in required mode (the CI <c>postgres19</c> job), so optional local runs stay green.
/// </summary>
public sealed class PostgresTestEnvironmentRequiredModeTests
{
    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData(" TRUE ", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void RequireFlagAcceptsOnlyOneOrTrue(string? raw, bool expected)
    {
        Assert.Equal(expected, PostgresTestEnvironment.IsRequiredFlag(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveConnectionStringThrowsWhenRequiredAndAbsent(string? raw)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => PostgresTestEnvironment.ResolveBaseConnectionString(raw, required: true));

        Assert.Contains(PostgresTestEnvironment.ConnectionStringEnvVar, ex.Message, StringComparison.Ordinal);
        Assert.Contains(PostgresTestEnvironment.RequirePostgreSqlTestsEnvVar, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveConnectionStringReturnsNullWhenOptionalAndAbsent(string? raw)
    {
        Assert.Null(PostgresTestEnvironment.ResolveBaseConnectionString(raw, required: false));
    }

    [Fact]
    public void ResolveConnectionStringTrimsConfiguredValue()
    {
        Assert.Equal(
            "Host=localhost;Database=postgres",
            PostgresTestEnvironment.ResolveBaseConnectionString(
                "  Host=localhost;Database=postgres  ",
                required: true));
    }

    [Theory]
    [InlineData(190000)]
    [InlineData(190001)]
    [InlineData(191000)]
    [InlineData(199999)]
    public void RequirePostgreSql19AcceptsMajor19(int serverVersionNum)
    {
        PostgresTestEnvironment.RequirePostgreSql19(serverVersionNum);
    }

    [Theory]
    [InlineData(170000)]
    [InlineData(180000)]
    [InlineData(200000)]
    [InlineData(90600)]
    public void RequirePostgreSql19ThrowsForOtherMajors(int serverVersionNum)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => PostgresTestEnvironment.RequirePostgreSql19(serverVersionNum));

        Assert.Contains("PostgreSQL 19", ex.Message, StringComparison.Ordinal);
        Assert.Contains(
            FormattableString.Invariant($"server_version_num={serverVersionNum}"),
            ex.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequiredModeLiveEnvironmentConnectsToPostgreSql19()
    {
        // Optional local runs keep the historical soft behavior; required mode
        // (CI postgres19 job) must provision a real disposable database and
        // fail here when the connection is absent or the major is not 19.
        if (!PostgresTestEnvironment.IsRequiredMode)
        {
            return;
        }

        await using PostgresTestEnvironment env =
            await PostgresTestEnvironment.CreateRequiredAsync();

        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        Assert.True(await db.Database.CanConnectAsync());

        await db.Database.OpenConnectionAsync();
        try
        {
            await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT current_setting('server_version_num')::integer";
            int serverVersionNum = Convert.ToInt32(
                await command.ExecuteScalarAsync(),
                System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(
                PostgresTestEnvironment.ExpectedPostgreSqlMajorVersion,
                PostgresTestEnvironment.MajorVersionOf(serverVersionNum));
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
