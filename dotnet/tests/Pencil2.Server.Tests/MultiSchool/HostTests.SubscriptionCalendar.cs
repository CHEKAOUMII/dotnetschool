using System.Net;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using Pencil2.Contracts;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed partial class HostTests
{
    private static readonly string[] VersionedSignInPaths =
        ["/api/v1/auth/login", "/api/v1/auth/change-password", "/api/v1/auth/invitations/preview"];

    [PostgreSql19Fact]
    public Task ReadOnlyCalendarGetDoesNotSettleExpiredReopeningInStorage() =>
        WithSchoolsAsync(async (db, host, _, _) =>
        {
            // The normal fixture grants access only to routing. This host also reads contracts.
            string? reader = new NpgsqlConnectionStringBuilder(db.RegistryReader).Username;
            using var quoting = new NpgsqlCommandBuilder();
            await SchoolSqlAsync(db.RegistryAdmin,
                $"GRANT SELECT ON registry.tenant_subscriptions TO {quoting.QuoteIdentifier(reader!)}");
            await W4ResourcesExecuteAsync(db.RegistryAdmin, """
                INSERT INTO registry.tenant_subscriptions (tenant_id, stored_state, period_start_utc, period_end_utc)
                VALUES (@a, 'ReadOnly', '2026-01-01', '2027-01-01'),
                       (@b, 'Active', '2026-01-01', '2027-01-01')
                """, ("a", db.IdA), ("b", db.IdB));

            using var a = host.GetTestClient();
            using var b = host.GetTestClient();
            var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
            var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
            const string expire = """
                UPDATE school_years SET state='reopened', closed_at='2026-11-01T00:00:00.000Z',
                    reopened_at='2026-11-02T00:00:00.000Z', reopen_until='2026-12-01T00:00:00.000Z'
                """;
            await SchoolSqlAsync(db.AdminA, expire);
            await SchoolSqlAsync(db.AdminB, expire);
            string before = await W4DataSnapshotSchoolYearsAsync(db.AdminA);
            var results = await Task.WhenAll(first.GetCalendarYearsAsync(), second.GetCalendarYearsAsync());
            Assert.All(results, response => Assert.Equal("closed", Assert.Single(response.Years).State, ignoreCase: true));
            Assert.Equal(before, await W4DataSnapshotSchoolYearsAsync(db.AdminA));
            Assert.Equal("closed", await SchoolSqlAsync(db.AdminB, "SELECT state FROM school_years WHERE reopen_until IS NULL"));
        }, configuration => configuration["Tenancy:SubscriptionEnforcementEnabled"] = "true");

    [PostgreSql19Fact]
    public Task RaisedMinimumRejectsLoginAndInvitationBeforeSchoolResolution() =>
        WithSchoolsAsync(async (_, host, credentials, _) =>
        {
            using var http = host.GetTestClient();
            http.DefaultRequestHeaders.Add(Pencil2HttpHeaders.AppVersion, "0.3.0");
            http.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SchoolCode, "DEMO-A");
            foreach (string path in VersionedSignInPaths)
            {
                using var response = await http.PostAsync(path, null);
                Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
                Assert.Equal("0.4.0", Assert.Single(response.Headers.GetValues(Pencil2HttpHeaders.AppMinVersion)));
            }
            http.DefaultRequestHeaders.Remove(Pencil2HttpHeaders.AppVersion);
            foreach (string path in VersionedSignInPaths)
            {
                using var response = await http.PostAsync(path, null);
                Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
                Assert.Equal("0.4.0", Assert.Single(response.Headers.GetValues(Pencil2HttpHeaders.AppMinVersion)));
                Assert.Contains("APP_VERSION_REQUIRED", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
            Assert.Equal(0, credentials.Calls);
        }, configuration => configuration["Server:MinClientVersion"] = "0.4.0");
}
