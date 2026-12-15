using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Reliability;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests;

public sealed class OperationInventoryPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture, ITestOutputHelper output)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    private static readonly string[] DailyRoutes = ["/api/v1/absences/daily-save", "/api/v1/absences/daily-save-checked"];

    // These POSTs are reviewed in the phase-four inventory. Any new exception needs a decision.
    private static readonly string[] ReviewedExceptions =
    [
        "/api/v1/auth/change-password",
        "/api/v1/auth/login",
        "/api/v1/auth/logout",
        "/api/v1/corrections/prepare",
        "/api/v1/drafts/access",
        "/api/v1/grades/exam-paper-tracking/screen",
        "/api/v1/grades/periodic-sheets/screen",
        "/api/v1/grades/results/screen",
        "/api/v1/grades/store/list",
        "/api/v1/grades/store/preview-reassignment",
        "/api/v1/grades/store/zero-grades",
        "/api/v1/imports/leases/acquire",
        "/api/v1/imports/leases/heartbeat",
        "/api/v1/imports/leases/release",
        "/api/v1/imports/massar-roster/preview",
        "/api/v1/imports/preview",
        "/api/v1/imports/stage",
        // Authenticated samples update in-memory office metrics only. No school mutation or replay receipt.
        "/api/v1/office-telemetry",
        "/api/v1/roster/students/list",
        "/api/v1/roster/students/search",
        "/api/v1/staff/attendance/affected-sections",
        "/api/v1/staff/attendance/impact",
        "/api/v1/staff/attendance/query",
        "/api/v1/staff/attendance/schedulable-dates",
        "/api/v1/staff/attendance/schedule",
        "/api/v1/staff/inspectors/query",
        "/api/v1/student-profile/issuance/{id:int}/cancelled",
        "/api/v1/student-profile/issuance/{id:int}/failed",
        "/api/v1/student-profile/issuance/{id:int}/submitted",
        "/api/v1/students/register/code-cycle-lookup",
        "/api/v1/students/status/query",
        "/api/v1/teachers/manage/affiliations/audit",
        "/api/v1/timetable/redistribution/grade-impact",
        "/monitor/login",
        "/monitor/logout",
    ];

    [PostgreSql19Fact]
    public void RegisteredMutationsHaveASingleCanonicalOperationOrAnExplicitException()
    {
        using var host = fixture.CreateSecondHost();
        using var http = host.CreateClient();
        var source = host.Services.GetRequiredService<EndpointDataSource>();
        var operations = new HashSet<string>(StringComparer.Ordinal);
        var exceptions = new List<string>();
        var daily = new List<string>();
        foreach (var endpoint in source.Endpoints.OfType<RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            if (methods is null || !methods.Any(m => m is "POST" or "PUT" or "DELETE" or "PATCH")) { continue; }
            string route = endpoint.RoutePattern.RawText!;
            var metadata = endpoint.Metadata.GetMetadata<IdempotencyMetadata>();
            var body = endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType;
            if (route == "/api/v1/office-telemetry")
            {
                Assert.Equal(["POST"], methods);
                Assert.Null(metadata);
                Assert.Equal(((Delegate)OfficeTelemetryEndpoint.ReceiveAsync).Method,
                    endpoint.Metadata.GetMetadata<System.Reflection.MethodInfo>());
            }
            output.WriteLine($"{string.Join(',', methods)} {route} {metadata?.CanonicalOperation ?? "-"} {metadata?.TransactionMode.ToString() ?? "-"} {body?.Name ?? "-"}");
            if (metadata is null)
            {
                exceptions.Add(route);
                continue;
            }
            if (metadata.CanonicalOperation == "absences.daily-save")
            {
                daily.Add(route);
                Assert.Equal(typeof(Pencil2.Contracts.SaveDailyAbsencesRequest), body);
                Assert.Equal(IdempotencyTransactionMode.Filter, metadata.TransactionMode);
            }
            else
            {
                Assert.True(operations.Add(metadata.CanonicalOperation), metadata.CanonicalOperation);
            }
            Assert.True(metadata.TransactionMode is IdempotencyTransactionMode.Filter or IdempotencyTransactionMode.Handler);
        }
        Assert.Equal(DailyRoutes, daily.Order(StringComparer.Ordinal));
        Assert.Equal(92, operations.Count);
        Assert.Equal(ReviewedExceptions, exceptions.Order(StringComparer.Ordinal));
    }
}
