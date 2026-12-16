using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

namespace Pencil2.Server.Tests.MultiSchool;

internal static class CompositionTestHost
{
    public static WebApplicationBuilder CreateBuilder(string? environmentName = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = environmentName });
        // The host validates every key for fallback school selection. Only the
        // test's explicit configuration belongs here, including in CI.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        return builder;
    }
}
