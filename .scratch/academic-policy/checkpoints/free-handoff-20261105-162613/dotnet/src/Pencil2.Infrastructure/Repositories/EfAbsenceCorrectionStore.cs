using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfAbsenceCorrectionStore : IAbsenceCorrectionStore
{
    private readonly AmbientDbScope ambient;
    private readonly IUnitOfWork unitOfWork;

    public EfAbsenceCorrectionStore(AmbientDbScope ambient, IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(ambient);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        this.ambient = ambient;
        this.unitOfWork = unitOfWork;
    }

    public async Task<AbsenceCorrectionSnapshot?> ReadSnapshotAsync(
        long studentId, string schoolYear, string cycleCode, DateOnly date, CancellationToken ct = default)
    {
        await using DbContextLease lease = ambient.Lease();
        return await ReadSnapshotAsync(lease.Context, studentId, schoolYear, cycleCode, date, ct)
            .ConfigureAwait(false);
    }

    public Task CorrectAsync(AbsenceCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AbsenceCorrection.Validate(request);
        return unitOfWork.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = ambient.Lease();
            Pencil2DbContext context = lease.Context;
            await RuleRevisionPublisher.InTransactionAsync(context, async () =>
            {
                await ApplyAsync(context, request, token).ConfigureAwait(false);
                return true;
            }, token).ConfigureAwait(false);
        }, ct);
    }

    private static async Task<AbsenceCorrectionSnapshot?> ReadSnapshotAsync(
        Pencil2DbContext context, long studentId, string year, string cycle, DateOnly date, CancellationToken ct)
    {
        var student = await context.Students.AsNoTracking()
            .Where(row => row.Id == studentId && row.SchoolYear == year && row.CycleCode == cycle)
            .Select(row => new { row.Id, row.Code, row.FullName, row.Section })
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (student is null)
        {
            return null;
        }

        List<AbsenceDay> dayRows = await context.AbsenceDays.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.StudentCode == student.Code && row.AbsenceDate == date && row.SchoolYear == year)
            .OrderBy(row => row.Id).ToListAsync(ct).ConfigureAwait(false);
        List<AbsenceDayCorrectionState> dayStates = dayRows.Select(ToState).ToList();
        List<AbsenceDayCorrectionState> activeDays = dayStates.Where(row => row.DeletedAt is null).ToList();
        AbsenceDayCorrectionState? activeDay = activeDays.FirstOrDefault();

        string month = date.Month.ToString(System.Globalization.CultureInfo.InvariantCulture);
        List<Absence> monthlyCandidates = await context.Absences.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.StudentCode == student.Code && row.SchoolYear == year)
            .ToListAsync(ct).ConfigureAwait(false);
        List<MonthlyAbsenceCorrectionState> monthlyStates = monthlyCandidates
            .Where(row => AbsenceMonth.Canonicalize(row.Month) == month)
            .OrderBy(row => row.Id).Select(ToState).ToList();

        if (activeDays.Count > 1 || activeDays.Any(row => row.CycleCode != cycle
                || row.StudentId.HasValue && row.StudentId.Value != studentId)
            || monthlyStates.Any(row => row.DeletedAt is null && row.CycleCode != cycle)
            || monthlyStates.Any(row => row.DeletedAt is null && row.StudentId.HasValue
                && row.StudentId.Value != studentId)
            || monthlyStates.Where(row => row.DeletedAt is null).GroupBy(row => row.AbsenceType).Any(group => group.Count() > 1))
        {
            throw Conflict();
        }

        string hash = AbsenceCorrection.Fingerprint(activeDay, dayStates, monthlyStates);
        return new AbsenceCorrectionSnapshot(student.Id, student.Code, student.FullName,
            student.Section ?? string.Empty, year, cycle, date, activeDay, dayStates, monthlyStates, hash);
    }

    private static async Task ApplyAsync(
        Pencil2DbContext context, AbsenceCorrectionRequest request, CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The absence correction requires a confirmed operation.");
        confirmation.RequireValid();
        AbsenceCorrectionSnapshot? snapshot = await ReadSnapshotAsync(context, request.StudentId,
            request.SchoolYear, request.CycleCode, request.AbsenceDate, ct).ConfigureAwait(false);
        if (snapshot is null || snapshot.StudentCode != request.StudentCode
            || snapshot.Section != request.Section || snapshot.StateHash != request.ExpectedStateHash
            || snapshot.Day?.Id != request.ExpectedDayId
            || !AbsenceCorrection.CalculateImpact(snapshot, request.ProposedDay).SequenceEqual(request.ExpectedImpact))
        {
            throw Conflict();
        }
        if (!confirmation.Matches(AbsenceCorrection.For(request)))
        {
            throw new InvalidOperationException("The confirmed absence correction input changed.");
        }
        EnsureChanged(snapshot.Day, request.ProposedDay);

        using AbsenceCorrectionPlan plan = AbsenceCorrectionPlan.Enter(context, request, confirmation);
        List<AbsenceDay> dayCandidates = await context.AbsenceDays.IgnoreQueryFilters()
            .Where(row => row.StudentCode == request.StudentCode && row.AbsenceDate == request.AbsenceDate
                && row.SchoolYear == request.SchoolYear).ToListAsync(ct).ConfigureAwait(false);
        AbsenceDay? currentDay = dayCandidates.SingleOrDefault(row => row.DeletedAt is null);
        List<Absence> monthlyCandidates = await context.Absences.IgnoreQueryFilters()
            .Where(row => row.StudentCode == request.StudentCode && row.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);
        string month = request.AbsenceDate.Month.ToString(System.Globalization.CultureInfo.InvariantCulture);
        List<Absence> monthlyRows = monthlyCandidates.Where(row => row.CycleCode == request.CycleCode
            && AbsenceMonth.Canonicalize(row.Month) == month).ToList();
        AbsenceDayCorrectionState? trackedDay = dayCandidates.Where(row => row.DeletedAt is null)
            .Select(ToState).FirstOrDefault();
        List<AbsenceDayCorrectionState> trackedDayStates = dayCandidates.Select(ToState).OrderBy(row => row.Id).ToList();
        List<MonthlyAbsenceCorrectionState> trackedMonthlyStates = monthlyCandidates
            .Where(row => AbsenceMonth.Canonicalize(row.Month) == month)
            .Select(ToState).OrderBy(row => row.Id).ToList();
        if (AbsenceCorrection.Fingerprint(trackedDay, trackedDayStates, trackedMonthlyStates) != snapshot.StateHash)
        {
            throw Conflict();
        }

        ApplyDaily(plan, context, currentDay, request);
        ApplyMonthly(plan, context, monthlyRows, request, snapshot);
        plan.RegisterAudit();
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
        confirmation.RequireValid();
    }

    private static void ApplyDaily(AbsenceCorrectionPlan plan, Pencil2DbContext context,
        AbsenceDay? current, AbsenceCorrectionRequest request)
    {
        if (request.ProposedDay is null)
        {
            if (current is null)
            {
                throw new InvalidOperationException("The selected absence no longer exists.");
            }
            current.DeletedAt = plan.WriteTime;
            plan.Register(context.Entry(current));
            return;
        }

        AbsenceDayCorrectionProposal proposed = request.ProposedDay;
        if (current is null)
        {
            AbsenceDay created = new()
            {
                StudentId = request.StudentId,
                StudentCode = request.StudentCode,
                AbsenceDate = request.AbsenceDate,
                IsFullDay = proposed.IsFullDay,
                Slots = proposed.Slots,
                Hours = proposed.Hours,
                AbsenceType = proposed.AbsenceType,
                Reason = proposed.Reason,
                Source = "manual",
                SchoolYear = request.SchoolYear,
                CycleCode = request.CycleCode,
                CreatedAt = plan.WriteTime,
            };
            context.AbsenceDays.Add(created);
            plan.Register(context.Entry(created));
            return;
        }

        current.IsFullDay = proposed.IsFullDay;
        current.Slots = proposed.Slots;
        current.Hours = proposed.Hours;
        current.AbsenceType = proposed.AbsenceType;
        current.Reason = proposed.Reason;
        plan.Register(context.Entry(current));
    }

    private static void ApplyMonthly(AbsenceCorrectionPlan plan, Pencil2DbContext context,
        List<Absence> monthlyRows, AbsenceCorrectionRequest request, AbsenceCorrectionSnapshot snapshot)
    {
        foreach (AbsenceMonthlyImpact impact in request.ExpectedImpact)
        {
            List<Absence> active = monthlyRows.Where(row => row.DeletedAt is null && row.AbsenceType == impact.Type).ToList();
            if (active.Count > 1)
            {
                throw Conflict();
            }
            Absence? existing = active.SingleOrDefault();
            if (Math.Abs(impact.NewHours - impact.OldHours) < 1e-6
                && Math.Abs(impact.NewDays - impact.OldDays) < 1e-6)
            {
                continue;
            }
            if (impact.NewHours <= 0 && impact.NewDays <= 0)
            {
                if (existing is not null)
                {
                    existing.DeletedAt = plan.WriteTime;
                    plan.Register(context.Entry(existing));
                }
                continue;
            }
            if (existing is null)
            {
                Absence created = new()
                {
                    StudentId = snapshot.StudentId,
                    StudentCode = snapshot.StudentCode,
                    Month = request.AbsenceDate.Month.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    AbsenceType = impact.Type,
                    Hours = impact.NewHours,
                    Days = impact.NewDays,
                    SchoolYear = request.SchoolYear,
                    CycleCode = request.CycleCode,
                    CreatedAt = plan.WriteTime,
                };
                context.Absences.Add(created);
                plan.Register(context.Entry(created));
                continue;
            }
            existing.Hours = impact.NewHours;
            existing.Days = impact.NewDays;
            plan.Register(context.Entry(existing));
        }
    }

    private static void EnsureChanged(AbsenceDayCorrectionState? old,
        AbsenceDayCorrectionProposal? proposed)
    {
        bool same = old is null ? proposed is null : proposed is not null
            && old.IsFullDay == proposed.IsFullDay && old.Slots == proposed.Slots
            && old.Hours == proposed.Hours && old.AbsenceType == proposed.AbsenceType
            && old.Reason == proposed.Reason;
        if (same)
        {
            throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
        }
    }

    private static AbsenceDayCorrectionState ToState(AbsenceDay row) => new(
        row.Id, row.StudentId, row.StudentCode, row.AbsenceDate, row.IsFullDay, row.Slots,
        row.Hours, row.AbsenceType, row.Reason, row.Source, row.SchoolYear, row.CycleCode,
        row.DeletedAt, row.CreatedAt);

    private static MonthlyAbsenceCorrectionState ToState(Absence row) => new(
        row.Id, row.StudentId, row.StudentCode, row.AbsenceDate, row.Month, row.AbsenceType,
        row.Hours, row.Days, row.Reason, row.SchoolYear, row.CycleCode, row.DeletedAt, row.CreatedAt);

    private static BusinessRuleException Conflict() => new(
        "تم تعديل سجل الغياب أو مجاميعه الشهرية؛ أعد تحميل البيانات قبل التصحيح.", "CONCURRENT_CHANGE");
}
