using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.Issuance;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Issuance;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Full PostgreSQL-backed student profile reads and writes, including profile tabs,
/// stage rules and calculation issuance history.
/// </summary>
public static class StudentProfileFullEndpoints
{
    public const string PageKey = "student-profile-prototype";

    public static void MapStudentProfileFullEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/student-profile");
        group.MapGet("/full", GetFullProfileAsync);
        group.MapGet("/tabs", GetTabsAsync);
        group.MapPost("/tabs/save", SaveTabAsync)
            .WithMetadata(new IdempotencyMetadata(
                "student-profile.tabs.save",
                Capability.ProfileWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/risk-snapshot", SaveRiskSnapshotAsync)
            .WithMetadata(new IdempotencyMetadata(
                "student-profile.risk-snapshot",
                Capability.ProfileWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/stage-rules/active", GetActiveRulesAsync);
        group.MapGet("/stage-rules/calculation", GetCalculationRulesAsync);
        group.MapGet("/stage-rules/preview", GetPreviewRulesAsync);
        group.MapPost("/issuance/prepare", PrepareIssuanceAsync)
            .WithMetadata(new IdempotencyMetadata(
                "student-profile.issuance.prepare",
                Capability.ProfileWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/issuance/{id:int}/submitted", MarkIssuanceSubmittedAsync);
        group.MapPost("/issuance/{id:int}/cancelled", MarkIssuanceCancelledAsync);
        group.MapPost("/issuance/{id:int}/failed", MarkIssuanceFailedAsync);
        group.MapGet("/issuance/{id:int}", GetIssuanceByIdAsync);
        group.MapGet("/issuance/by-key", GetIssuanceByKeyAsync);
        group.MapGet("/issuance/student", ListIssuancesAsync);
    }

    private static async Task<IResult> GetFullProfileAsync(
        HttpContext httpContext,
        string studentCode,
        string? schoolYear,
        DateOnly? referenceDate,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        IStudentRepository students,
        IGradeStore grades,
        IAbsenceRepository absences,
        IStageRuleSetStore rules,
        CalculationPreviewTokenService previewTokens,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequireAcademicScopeAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        string code = RequireStudentCode(studentCode);
        StudentProfileQuery query = new(
            actor,
            students,
            grades,
            absences,
            rules,
            httpContext.RequestServices.GetService<TimeProvider>(),
            httpContext.RequestServices.GetService<ISectionLevelProvider>(),
            httpContext.RequestServices.GetService<LevelAgePolicyService>());
        StudentProfileDto profile = await query
            .BuildAsync(code, context.SelectedSchoolYear!, referenceDate, ct)
            .ConfigureAwait(false);

        // Bind the exact canonical snapshot of this authoritative profile to
        // the authenticated actor/session so preparation can prove the frozen
        // record is the preview the server actually issued.
        AcademicGradingSnapshot canonicalSnapshot = AcademicGradingSnapshot.FromProfile(
            profile, context.SelectedSchoolYear!, context.ActiveCycleCode!, blank: false);
        (string previewToken, DateTimeOffset previewExpiresAtUtc) =
            previewTokens.Issue(context, canonicalSnapshot, code);

        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new StudentProfileFullResponse(
            context.ActiveCycleCode!,
            context.SelectedSchoolYear!,
            code,
            profile,
            previewToken,
            previewExpiresAtUtc));
    }

    private static async Task<IResult> GetTabsAsync(
        HttpContext httpContext,
        string studentCode,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IProfileRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequireAcademicScopeAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        string code = RequireStudentCode(studentCode);
        IReadOnlyList<ProfileTabRow> tabs = await repository.ListTabsAsync(
            code, context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false);
        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new StudentProfileTabsResponse(
            context.ActiveCycleCode!,
            context.SelectedSchoolYear!,
            code,
            tabs));
    }

    private static async Task<IResult> SaveTabAsync(
        StudentProfileSaveTabRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        IAcademicWriteGuard guard,
        IProfileRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await RequireAcademicScopeAsync(
            accessor, dbFactory, request.SchoolYear, ct).ConfigureAwait(false);
        string cycleCode = guard.Require(AcademicWriteIntent.ForYear(
            Capability.ProfileWrite, context.SelectedSchoolYear!));
        EnsureExpectedScope(request.ExpectedScope, request.SchoolYear, cycleCode, actor.Current.UserId);

        SaveTabResult sanitized = ProfileTabSanitizer.Sanitize(
            request.TabKey, request.RawDataJson, out string sanitizedJson);
        var writeOutcome = context.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Student profile tab saves require an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            // Validation failures are 200 responses in this contract. Store their
            // receipt in a transaction too, without writing a profile row.
            if (!sanitized.Ok)
            {
                IResult invalid = Results.Ok(new StudentProfileSaveTabResponse(
                    sanitized.Ok, sanitized.Error, sanitized.Code, sanitized.UpdatedAt));
                await writeOutcome(invalid, writeCt).ConfigureAwait(false);
                return invalid;
            }

            SaveTabOutcome outcome = await repository.SaveTabAsync(
                RequireStudentCode(request.StudentCode),
                context.SelectedSchoolYear!,
                cycleCode,
                request.TabKey.Trim(),
                sanitizedJson,
                actor.Current.UserId.ToString(CultureInfo.InvariantCulture),
                request.ExpectedUpdatedAt,
                writeCt).ConfigureAwait(false);
            SaveTabResult result = outcome.Status switch
            {
                SaveTabStatus.Saved => new SaveTabResult(true, null, null, outcome.UpdatedAt),
                SaveTabStatus.Conflict => new SaveTabResult(
                    false, "تم تعديل هذه البيانات في جلسة أخرى", "CONCURRENT_CHANGE"),
                SaveTabStatus.UnknownStudent => new SaveTabResult(
                    false, "التلميذ غير مسجل في السلك أو السنة المحددين"),
                SaveTabStatus.ForeignCycle => new SaveTabResult(
                    false, "ملف التلميذ لا ينتمي إلى السلك التعليمي النشط"),
                SaveTabStatus.ScopeChanged => new SaveTabResult(
                    false, "انتهى سياق الحفظ؛ أعد تحميل الملف قبل الحفظ", ProfileTabService.ScopeChangedCode),
                _ => new SaveTabResult(false, "فشل الحفظ"),
            };
            IResult response = Results.Ok(new StudentProfileSaveTabResponse(
                result.Ok, result.Error, result.Code, result.UpdatedAt));
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> SaveRiskSnapshotAsync(
        StudentProfileRiskSnapshotRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        IAcademicWriteGuard guard,
        IProfileRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await RequireAcademicScopeAsync(
            accessor, dbFactory, request.SchoolYear, ct).ConfigureAwait(false);
        string cycleCode = guard.Require(AcademicWriteIntent.ForYear(
            Capability.ProfileWrite, context.SelectedSchoolYear!));
        EnsureExpectedScope(request.ExpectedScope, request.SchoolYear, cycleCode, actor.Current.UserId);
        var writeOutcome = context.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Student profile risk saves require an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            long? score = request.RiskScore is { } riskScore && double.IsFinite(riskScore)
                ? (long)Math.Round(riskScore, MidpointRounding.AwayFromZero)
                : null;
            string? level = request.RiskLevel is { Length: > 50 } riskLevel
                ? riskLevel[..50]
                : request.RiskLevel;
            await repository.SaveRiskSnapshotAsync(
                RequireStudentCode(request.StudentCode),
                context.SelectedSchoolYear!,
                cycleCode,
                score,
                level,
                actor.Current.UserId.ToString(CultureInfo.InvariantCulture),
                writeCt).ConfigureAwait(false);
            IResult response = Results.Ok(true);
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> GetActiveRulesAsync(
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStageRuleSetStore rules,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequireAcademicScopeAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        RuleSetPayload? payload = await rules.GetActiveAsync(
            context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false);
        return Results.Ok(new StudentProfileStageRulesResponse(
            context.ActiveCycleCode!, context.SelectedSchoolYear!, payload));
    }

    private static Task<IResult> GetCalculationRulesAsync(
        string? schoolYear,
        DateOnly referenceDate,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStageRuleSetStore rules,
        CancellationToken ct) =>
        GetDatedRulesAsync(
            schoolYear, referenceDate, accessor, dbFactory, rules,
            (store, year, cycle, date, token) => store.GetForCalculationAsync(year, cycle, date, token),
            ct);

    private static Task<IResult> GetPreviewRulesAsync(
        string? schoolYear,
        DateOnly referenceDate,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStageRuleSetStore rules,
        CancellationToken ct) =>
        GetDatedRulesAsync(
            schoolYear, referenceDate, accessor, dbFactory, rules,
            (store, year, cycle, date, token) => store.GetForPreviewAsync(year, cycle, date, token),
            ct);

    private static async Task<IResult> GetDatedRulesAsync(
        string? schoolYear,
        DateOnly referenceDate,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStageRuleSetStore rules,
        Func<IStageRuleSetStore, string, string, DateOnly, CancellationToken, Task<RuleSetPayload?>> load,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequireAcademicScopeAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        RuleSetPayload? payload = await load(
            rules, context.SelectedSchoolYear!, context.ActiveCycleCode!, referenceDate, ct).ConfigureAwait(false);
        return Results.Ok(new StudentProfileStageRulesResponse(
            context.ActiveCycleCode!, context.SelectedSchoolYear!, payload));
    }

    private static async Task<IResult> PrepareIssuanceAsync(
        StudentProfilePrepareIssuanceRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CalculationPreviewTokenService previewTokens,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        CalculationIssuanceRecord record = request.Record
            ?? throw new BusinessRuleException(
                "A calculation issuance record is required.",
                CalculationPreviewTokenService.PreviewMismatchCode);
        ServerRequestContext context = await RequireAcademicScopeAsync(
            accessor, dbFactory, record.DocumentSchoolYear, ct).ConfigureAwait(false);
        ActorContext activeActor = actor.Current;
        IssuanceEntitlement.RequireWrite(activeActor, record.CycleCode);
        if (!string.Equals(record.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal)
            || !string.Equals(record.DataSchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "السجل لا ينتمي إلى السلك والسنة الدراسيين النشطين.");
        }

        // Require provenance: the frozen record must be the exact snapshot of
        // the preview this server authenticated for this session and student.
        // No record is appended when the preview is missing, expired, or mismatched.
        ArgumentNullException.ThrowIfNull(previewTokens);
        (record.GradingSnapshotJson, record.GradingSnapshotHash) =
            previewTokens.Validate(request.PreviewToken, context, record);

        record.CycleCode = context.ActiveCycleCode!;
        record.DocumentSchoolYear = context.SelectedSchoolYear!;
        record.ActorUserId = activeActor.UserId.ToString(CultureInfo.InvariantCulture);
        record.ActorName = activeActor.Username;
        CalculationIssuanceRecord prepared = await store.PrepareAsync(record, ct).ConfigureAwait(false);
        return Results.Ok(prepared);
    }

    private static async Task<IResult> MarkIssuanceSubmittedAsync(
        int id,
        StudentProfileIssuanceSubmittedRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        CalculationIssuanceRecord? record = await RequireIssuanceAsync(
            id, accessor, dbFactory, actor, store, ct).ConfigureAwait(false);
        if (record is null)
        {
            return Results.NotFound();
        }

        CalculationIssuanceRecord outcome = await store
            .MarkSubmittedAsync(id, request.Destination, ct)
            .ConfigureAwait(false);
        return Results.Ok(outcome);
    }

    private static async Task<IResult> MarkIssuanceCancelledAsync(
        int id,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CancellationToken ct)
    {
        if (await RequireIssuanceAsync(id, accessor, dbFactory, actor, store, ct).ConfigureAwait(false) is null)
        {
            return Results.NotFound();
        }

        CalculationIssuanceRecord outcome = await store
            .MarkCancelledAsync(id, ct)
            .ConfigureAwait(false);
        return Results.Ok(outcome);
    }

    private static async Task<IResult> MarkIssuanceFailedAsync(
        int id,
        StudentProfileIssuanceFailedRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.FailureReason))
        {
            return Results.BadRequest(new ApiErrorResponse(
                "ISSUANCE_FAILURE_REASON_REQUIRED",
                "A failure reason is required.",
                "Validation",
                string.Empty));
        }

        if (await RequireIssuanceAsync(id, accessor, dbFactory, actor, store, ct).ConfigureAwait(false) is null)
        {
            return Results.NotFound();
        }

        CalculationIssuanceRecord outcome = await store
            .MarkFailedAsync(id, request.FailureReason.Trim(), ct)
            .ConfigureAwait(false);
        return Results.Ok(outcome);
    }

    private static async Task<IResult> GetIssuanceByIdAsync(
        int id,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CancellationToken ct)
    {
        CalculationIssuanceRecord? record = await RequireIssuanceReadAsync(
            id, accessor, dbFactory, actor, store, ct).ConfigureAwait(false);
        return record is null ? Results.NotFound() : Results.Ok(record);
    }

    private static async Task<IResult> GetIssuanceByKeyAsync(
        string key,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return Results.BadRequest(new ApiErrorResponse(
                "ISSUANCE_KEY_REQUIRED", "An issuance key is required.", "Validation", string.Empty));
        }

        ServerRequestContext context = await RequireCurrentAcademicScopeAsync(
            accessor, dbFactory, ct).ConfigureAwait(false);
        IssuanceEntitlement.RequireRead(actor.Current, context.ActiveCycleCode);
        CalculationIssuanceRecord? record = await store
            .GetByKeyAsync(key.Trim(), context.ActiveCycleCode, ct)
            .ConfigureAwait(false);
        return record is null || !IsRecordInScope(record, context)
            ? Results.NotFound()
            : Results.Ok(record);
    }

    private static async Task<IResult> ListIssuancesAsync(
        string studentCode,
        string? documentSchoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequireAcademicScopeAsync(
            accessor, dbFactory, documentSchoolYear, ct).ConfigureAwait(false);
        IssuanceEntitlement.RequireRead(actor.Current, context.ActiveCycleCode);
        IReadOnlyList<CalculationIssuanceRecord> rows = await store.ListByStudentAsync(
            RequireStudentCode(studentCode),
            context.ActiveCycleCode,
            context.SelectedSchoolYear,
            ct).ConfigureAwait(false);
        return Results.Ok(rows);
    }

    private static async Task<CalculationIssuanceRecord?> RequireIssuanceAsync(
        int id,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequireCurrentAcademicScopeAsync(
            accessor, dbFactory, ct).ConfigureAwait(false);
        CalculationIssuanceRecord? record = await store
            .GetByIdAsync(id, context.ActiveCycleCode, ct)
            .ConfigureAwait(false);
        if (record is null || !IsRecordInScope(record, context))
        {
            return null;
        }

        IssuanceEntitlement.RequireWrite(actor.Current, record.CycleCode);
        return record;
    }

    private static async Task<CalculationIssuanceRecord?> RequireIssuanceReadAsync(
        int id,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor,
        ICalculationIssuanceStore store,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequireCurrentAcademicScopeAsync(
            accessor, dbFactory, ct).ConfigureAwait(false);
        IssuanceEntitlement.RequireRead(actor.Current, context.ActiveCycleCode);
        CalculationIssuanceRecord? record = await store
            .GetByIdAsync(id, context.ActiveCycleCode, ct)
            .ConfigureAwait(false);
        return record is not null && IsRecordInScope(record, context) ? record : null;
    }

    private static bool IsRecordInScope(
        CalculationIssuanceRecord record,
        ServerRequestContext context) =>
        string.Equals(record.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal)
        && string.Equals(record.DocumentSchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal);

    private static async Task<ServerRequestContext> RequireAcademicScopeAsync(
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        string? schoolYear,
        CancellationToken ct)
    {
        ServerRequestContext? current = accessor.Current;
        if (current is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        string year = string.IsNullOrWhiteSpace(schoolYear)
            ? current.SelectedSchoolYear?.Trim() ?? string.Empty
            : schoolYear.Trim();
        return await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            year,
            PageKey,
            ct).ConfigureAwait(false);
    }

    private static Task<ServerRequestContext> RequireCurrentAcademicScopeAsync(
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct) =>
        RequireAcademicScopeAsync(accessor, dbFactory, schoolYear: null, ct);

    private static string RequireStudentCode(string studentCode)
    {
        string code = studentCode?.Trim() ?? string.Empty;
        if (code.Length is < 1 or > 64)
        {
            throw new StudentValidationException("رمز التلميذ مطلوب وصالح.");
        }

        return code;
    }

    private static void EnsureExpectedScope(
        ProfileWriteScope? expected,
        string schoolYear,
        string cycleCode,
        long userId)
    {
        if (expected is null)
        {
            return;
        }

        if (expected.UserId != userId
            || !string.Equals(expected.SchoolYear.Trim(), schoolYear.Trim(), StringComparison.Ordinal)
            || !string.Equals(expected.CycleCode.Trim(), cycleCode, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "تغير نطاق الجلسة أثناء الحفظ؛ أعد تحميل الملف.",
                ProfileTabService.ScopeChangedCode);
        }
    }
}
