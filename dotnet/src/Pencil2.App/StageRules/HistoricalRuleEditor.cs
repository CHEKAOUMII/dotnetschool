using System.Globalization;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;

namespace Pencil2.App.StageRules;

/// <summary>Captures a rule revision and its requested change before the confirmation dialog.</summary>
public sealed class HistoricalRuleEditor(
    CorrectionExecution corrections, IStageRuleSetStore rules, IRuleCorrectionService writer,
    IMessageService messages, TimeProvider clock)
{
    public bool IsHistorical(string schoolYear) => CorrectionEligibility.IsHistoricalSchoolYear(schoolYear, clock);

    public async Task<RuleEditResult?> ApplyAsync(RuleCorrectionChange change, CancellationToken ct)
    {
        RuleSetPayload? payload = await rules.GetActiveAsync(change.SchoolYear, change.CycleCode, ct)
            .ConfigureAwait(true);
        if (payload?.RuleSet is not { } source)
        {
            return new RuleEditResult(false, StageRuleErrorCodes.RulesUnavailable);
        }

        var request = new RuleCorrectionRequest(change, source.Id, source.Revision);
        using PendingCorrection pending = corrections.Prepare(RuleCorrection.For(request));
        string requested = change.Reset ? "العودة إلى القيمة الرسمية" : FormatValue(change);
        ConfirmResult answer = await messages.ConfirmAsync(new ConfirmRequest(
            "تصحيح قواعد سنة سابقة",
            $"السنة {change.SchoolYear}، السلك {change.CycleCode}، المادة {change.SubjectCode}، "
                + $"المستوى {change.LevelCode}، المسلك {change.StreamCode}، نسخة القواعد {source.Revision}.",
            ConfirmType.Warning,
            Detail: $"القيمة الحالية: {OriginalValue(payload, change)}. المطلوب: {requested}. "
                + "قد يؤثر التصحيح في النتائج والوثائق المستخرجة لاحقاً. تبقى نسخة القواعد السابقة محفوظة.",
            ConfirmText: "تأكيد تصحيح السنة السابقة", RequireInput: true,
            InputPlaceholder: "سبب التصحيح مطلوب", InputValue: change.Reason), ct).ConfigureAwait(true);
        if (!answer.Confirmed)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(answer.Input))
        {
            return new RuleEditResult(false, StageRuleErrorCodes.ReasonRequired);
        }

        using ConfirmedCorrection confirmed = pending.Confirm(answer.Input);
        request = request with { Change = change with { Reason = answer.Input.Trim() } };
        return await confirmed.ExecuteAsync(token => writer.CorrectAsync(request, token), ct)
            .ConfigureAwait(true);
    }

    private static string FormatValue(RuleCorrectionChange change) => change.Kind == RuleCorrectionKind.Weight
        ? $"الفروض {change.Value / 100m:0.##}%، الأنشطة {change.ActivityValue / 100m:0.##}%"
        : change.Value.ToString(CultureInfo.InvariantCulture);

    private static string OriginalValue(RuleSetPayload payload, RuleCorrectionChange change)
    {
        if (change.Kind == RuleCorrectionKind.Coefficient)
        {
            CoefficientRuleRow? row = payload.Coefficients.Where(row => row.CycleCode == change.CycleCode
                && row.LevelCode == change.LevelCode && row.StreamCode == change.StreamCode
                && row.SubjectCode == change.SubjectCode).OrderByDescending(row => row.Source == RuleSource.Custom)
                .FirstOrDefault();
            return row?.Coefficient.ToString(CultureInfo.InvariantCulture) ?? "لا توجد قاعدة لهذا المفتاح";
        }

        if (change.Kind == RuleCorrectionKind.ExamCount)
        {
            ExamCountRuleRow? row = payload.ExamCounts.Where(row => row.CycleCode == change.CycleCode
                && row.LevelCode == change.LevelCode && row.SubjectCode == change.SubjectCode)
                .OrderByDescending(row => row.Source == RuleSource.Custom).FirstOrDefault();
            return row?.ExamCount.ToString(CultureInfo.InvariantCulture) ?? "لا توجد قاعدة لهذا المفتاح";
        }

        SubjectWeightRuleRow? weight = payload.Weights.Where(row => row.CycleCode == change.CycleCode
            && (string.IsNullOrWhiteSpace(row.LevelCode) ? "*" : row.LevelCode) == (string.IsNullOrWhiteSpace(change.LevelCode) ? "*" : change.LevelCode)
            && row.SubjectCode == change.SubjectCode).OrderByDescending(row => row.Source == RuleSource.Custom)
            .FirstOrDefault();
        return weight is null ? "لا توجد قاعدة لهذا المفتاح"
            : $"الفروض {weight.ExamWeightBps / 100m:0.##}%، الأنشطة {weight.ActivityWeightBps / 100m:0.##}%";
    }
}
