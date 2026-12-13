using System.Globalization;
using System.Net;
using System.Net.Http;
using Pencil2.App.Common.Errors;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Contracts.Client;
using Xunit;

namespace Pencil2.App.Tests.Shell;

public sealed class MonitoringBoundaryTests
{
    [Fact]
    public void SchoolNavigationHasNoMonitoringEntry()
    {
        PageRegistry registry = new();
        Assert.DoesNotContain(registry.Pages, page =>
            page.Id.Contains("monitor", StringComparison.OrdinalIgnoreCase));
        foreach (string role in Roles.All)
        {
            Assert.False(registry.CanAccess(role, "monitor"));
            Assert.False(registry.CanAccess(role, "developer-monitoring"));
        }
    }

    [Theory]
    [InlineData("ar", "لم يتأكد الحفظ")]
    [InlineData("fr", "reste à confirmer")]
    public void OutageExplainsUnconfirmedSaveAndHidesInfrastructure(string culture, string message)
    {
        ResxLocalizer localizer = new() { CurrentCulture = CultureInfo.GetCultureInfo(culture) };
        Exception[] failures =
        [
            new HttpRequestException("private-host"),
            new TaskCanceledException("private-host", new TimeoutException()),
            new Pencil2ApiException(HttpStatusCode.ServiceUnavailable, "DB_BUSY", "private-host"),
            new Pencil2ApiException(HttpStatusCode.ServiceUnavailable, "UNAVAILABLE", "private-host"),
        ];
        foreach (Exception failure in failures)
        {
            var error = ErrorPresenter.Present(failure, localizer, Serilog.Log.Logger, () => "REF-31");
            Assert.Contains(message, error.Message, StringComparison.Ordinal);
            Assert.Contains("REF-31", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("private-host", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("DB_BUSY", error.Message, StringComparison.Ordinal);
        }
    }
}
