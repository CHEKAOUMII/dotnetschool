using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data.StageRules;

public sealed partial class EfReferenceDataService
{
    public async Task<RuleEditResult> CorrectAsync(RuleCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Rule correction requires a confirmed operation.");
        if (!confirmation.Matches(RuleCorrection.For(request))
            || request.Change.Reason != confirmation.Reason)
        {
            throw new InvalidOperationException("The rule correction differs from the confirmed request.");
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, Capability.RuleEdit);
        if (actor.UserId != confirmation.ActorId || AccessPolicy.RequireCycle(actor) != request.Change.CycleCode)
        {
            throw new InvalidOperationException("The rule correction actor or cycle changed.");
        }

        return await new EfUnitOfWork(_db).ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _db.Lease();
            return await RuleRevisionPublisher.InTransactionAsync(lease.Context, async () =>
            {
                RuleSet? source = await FindActiveSetAsync(lease.Context, request.Change.SchoolYear, token);
                if (source is null || source.Id != request.ExpectedRuleSetId
                    || source.Revision != request.ExpectedRevision)
                {
                    throw new BusinessRuleException(
                        StageRuleErrorCodes.GetMessage(StageRuleErrorCodes.InvalidRuleVersion),
                        StageRuleErrorCodes.InvalidRuleVersion);
                }

                RuleCorrectionPlan plan = await RuleCorrectionPlan.CreateAsync(
                    lease.Context, request, source, CurrentUserName, token);
                using (plan.Enter())
                {
                    RuleEditResult result = await ApplyCorrectionAsync(request.Change, token);
                    plan.RequireCompleted(result.Ok);
                    return result;
                }
            }, token);
        }, ct);
    }

    private Task<RuleEditResult> ApplyCorrectionAsync(RuleCorrectionChange change, CancellationToken ct) =>
        (change.Kind, change.Reset) switch
        {
            (RuleCorrectionKind.Coefficient, false) => UpsertCustomCoefficientAsync(change.SchoolYear,
                new CoefficientEdit { CycleCode = change.CycleCode, LevelCode = change.LevelCode,
                    StreamCode = change.StreamCode, SubjectCode = change.SubjectCode, Coefficient = change.Value },
                change.Reason, change.MemoRef, ct),
            (RuleCorrectionKind.Coefficient, true) => ResetCoefficientToOfficialAsync(change.SchoolYear,
                change.CycleCode, change.LevelCode, change.StreamCode, change.SubjectCode, change.Reason, change.MemoRef, ct),
            (RuleCorrectionKind.ExamCount, false) => UpsertCustomExamCountAsync(change.SchoolYear,
                new ExamCountEdit { CycleCode = change.CycleCode, LevelCode = change.LevelCode,
                    SubjectCode = change.SubjectCode, ExamCount = change.Value }, change.Reason, change.MemoRef, ct),
            (RuleCorrectionKind.ExamCount, true) => ResetExamCountToOfficialAsync(change.SchoolYear,
                change.CycleCode, change.LevelCode, change.SubjectCode, change.Reason, change.MemoRef, ct),
            (RuleCorrectionKind.Weight, false) => UpsertCustomWeightAsync(change.SchoolYear,
                new SubjectWeightEdit { CycleCode = change.CycleCode, LevelCode = change.LevelCode, SubjectCode = change.SubjectCode,
                    ExamWeightBps = change.Value, ActivityWeightBps = change.ActivityValue }, change.Reason, change.MemoRef, ct),
            (RuleCorrectionKind.Weight, true) => ResetWeightToOfficialAsync(change.SchoolYear,
                change.CycleCode, change.LevelCode, change.SubjectCode, change.Reason, change.MemoRef, ct),
            _ => throw new InvalidOperationException("Unknown rule correction kind."),
        };
}
