using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class StudentAccessOutputEndpoints
{
    public const string PageId = "students-access-codes";

    public static void MapStudentAccessOutputEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/students/access-codes/output-audit", RecordAsync)
            .WithMetadata(new IdempotencyMetadata("students.access-codes.audit", Capability.PageView(PageId), IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    private static async Task<IResult> RecordAsync(StudentAccessOutputNotice[] notices,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory,
        IStudentAccessOutputAudit audit, TimeProvider clock, CancellationToken ct)
    {
        ServerRequestContext context = accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        await ServerPageAccessGuard.RequirePageAccessAsync(factory, context.Session.Role, PageId, ct).ConfigureAwait(false);
        if (notices.Length is < 1 or > 200 || notices.Any(notice => notice is null
            || notice.StudentCount <= 0
            || (notice.SchoolYear is not null && !StudentAccessOutputEvent.IsRecordableSchoolYear(notice.SchoolYear))
            || (notice.CycleCode is not null && !CycleCodes.IsKnown(notice.CycleCode))
            || notice.Format is not (StudentAccessOutputEvent.PrintFormat or StudentAccessOutputEvent.ExcelFormat
                or StudentAccessOutputEvent.WordFormat or StudentAccessOutputEvent.TextFormat)))
        {
            throw new BusinessRuleException("بيانات تسجيل مخرجات الأقنان السرية غير صالحة.", "INVALID_ACCESS_CODE_OUTPUT_AUDIT");
        }

        DateTime acceptedAt = clock.GetUtcNow().UtcDateTime;
        StudentAccessOutputEvent[] events = notices.Select(notice => new StudentAccessOutputEvent(context.Session.UserId,
            acceptedAt, notice.SchoolYear?.Trim(), notice.CycleCode, notice.StudentCount, notice.Format)).ToArray();
        await audit.RecordAcceptedAsync(events, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }
}
