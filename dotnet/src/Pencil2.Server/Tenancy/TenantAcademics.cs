using Pencil2.Application.Calendar;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy;

internal static class TenantAcademics
{
    internal static void AddTenantAcademics(this IServiceCollection services)
    {
        services.AddTenantAcademicData();
        services.AddSchoolServices();
        services.AddStudentManagementServerServices();
        services.AddTransient<IdempotencyEndpointFilter>();
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddProblemDetails();
    }

    // Installed inside the verified routing and live authorization scopes.
    internal static void UseTenantAcademics(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var services = context.RequestServices;
            if (services.GetRequiredService<ServerRequestContextAccessor>().Current is not null
                && !context.Request.Path.StartsWithSegments("/api/v1/auth"))
            {
                await services.GetRequiredService<ISchoolCalendar>().RefreshAsync(context.RequestAborted);
            }
            await next(context);
        });
        // The outer filter resumes after the idempotency transaction commits.
        app.MapCalendarAndSettingsEndpoints().AddEndpointFilter(async (invocation, next) =>
        {
            object? result = await next(invocation);
            var http = invocation.HttpContext;
            if (!HttpMethods.IsGet(http.Request.Method) && !http.Response.HasStarted)
            {
                long version = http.RequestServices.GetRequiredService<IConfigVersionService>().CurrentVersion;
                http.Response.Headers[Pencil2.Contracts.Pencil2HttpHeaders.ConfigVersion] =
                    version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return result;
        });
        app.MapPost("/api/v1/drafts/access", DraftAccessEndpoint.OpenAsync);
        app.MapRosterEndpoints();
        app.MapStudentManagementEndpoints();
        app.MapDailyAbsencesEndpoints();
        app.MapGradeStoreEndpoints();
    }
}
