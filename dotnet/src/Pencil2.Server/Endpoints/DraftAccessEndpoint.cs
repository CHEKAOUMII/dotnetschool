using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class DraftAccessEndpoint
{
    internal static async Task<IResult> OpenAsync(HttpContext http, DraftAccessRequest request,
        ServerRequestContextAccessor accessor, IAcademicWriteGuard guard, IConfiguration configuration,
        IDbContextFactory<ServerOperationalDbContext> factory, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (request.Target is not { } target || string.IsNullOrWhiteSpace(target.Section)
            || target.PageNumber < 1 || target.Page is not ("grades-sheets" or "absence-daily" or "students-movement" or "staff-daily-report"))
        {
            return Results.BadRequest();
        }

        var context = await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, target.Year, target.Page, ct);
        if (target.Cycle != context.ActiveCycleCode || target.Year != context.SelectedSchoolYear)
        {
            return Results.BadRequest();
        }

        string operation;
        if (target.Page == "staff-daily-report")
        {
            if (target.Section != "new" || target.Date is not { } day || SchoolYearCalendar.FromDate(day) != target.Year
                || target.PageNumber != 1 || target.Subject is not null || target.Semester is not null)
            {
                return Results.BadRequest();
            }
            guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, target.Year));
            operation = "staff.daily-report.notes.create";
        }
        else if (target.Page == "students-movement")
        {
            if (target.Section != "new" || target.Date is not null || target.PageNumber != 1)
            {
                return Results.BadRequest();
            }
            guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, target.Year));
            operation = "students.movements.record";
        }
        else if (target.Page == "grades-sheets")
        {
            if (string.IsNullOrWhiteSpace(target.Subject) || string.IsNullOrWhiteSpace(target.Semester)
                || target.Date is not null) { return Results.BadRequest(); }
            guard.Require(AcademicWriteIntent.ForGradeEntry(target.Year, target.Section, target.Subject, target.Semester));
            operation = "grades.store.save-many";
        }
        else
        {
            if (target.Date is not { } date || SchoolYearCalendar.FromDate(date) != target.Year)
            {
                return Results.BadRequest();
            }
            guard.Require(AcademicWriteIntent.ForAbsenceDate(target.Year, date, target.Section));
            operation = "absences.daily-save";
        }

        // The draft key is bound to one institution. In multi-school hosting that
        // institution is the verified tenant of the current operation, never a
        // shared server setting or anything client-supplied, so a draft key minted
        // for school A cannot open (or match receipts in) school B. Single-school
        // hosting keeps the configured institution exactly as before.
        var options = configuration.GetSection("InputProtection");
        TenantOperationScope? tenantScope = http.RequestServices.GetService<TenantOperationScope>();
        Guid institution;
        if (tenantScope is not null)
        {
            TenantDestination destination;
            try
            {
                destination = tenantScope.RequireCurrent();
            }
            catch (InvalidOperationException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            institution = destination.TenantId;
        }
        else if (!Guid.TryParse(options["InstitutionId"], out institution) || institution == Guid.Empty)
        {
            return Results.NotFound();
        }

        if (!options.GetValue<bool>("Enabled:" + target.Page)
            || !Guid.TryParse(options["DeploymentId"], out var deployment) || deployment == Guid.Empty
            || options["MasterKey"] is not { } secret)
        {
            return Results.NotFound();
        }

        long user = context.Session.UserId;
        byte[] master = new byte[32];
        try
        {
            if (!Convert.TryFromBase64String(secret, master, out int count) || count != master.Length)
            {
                return Results.NotFound();
            }
            byte[] key = HMACSHA256.HashData(master, JsonSerializer.SerializeToUtf8Bytes(
                new { purpose = "nibras-draft-v1", deployment, institution, user, target }));
            DraftOutcome outcome = DraftOutcome.Unknown;
            if (request.Receipt is { RequestHash.Length: 64 } receipt)
            {
                byte[] receiptKey = DraftOperationIds.DeriveKey(key);
                bool matches = DraftOperationIds.Matches(receiptKey, receipt.OperationId);
                CryptographicOperations.ZeroMemory(receiptKey);
                if (matches)
                {
                    await using var db = await factory.CreateDbContextAsync(ct);
                    var result = await db.IdempotencyOutcomes.AsNoTracking()
                        .Where(x => x.UserId == user && x.RouteKey == operation && x.OperationId == receipt.OperationId
                            && x.RequestHash == receipt.RequestHash)
                        .Select(x => new { x.IsInFlight, x.StatusCode }).SingleOrDefaultAsync(ct);
                    if (result is { IsInFlight: true }) { outcome = DraftOutcome.InFlight; }
                    else if (result is { StatusCode: >= 200 and < 300 }) { outcome = DraftOutcome.Applied; }
                }
            }
            return Results.Ok(new DraftAccessResponse(user, deployment.ToString("N"), institution.ToString("N"), key, outcome));
        }
        finally { CryptographicOperations.ZeroMemory(master); }
    }
}
