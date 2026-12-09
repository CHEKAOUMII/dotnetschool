using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Absences;
using Pencil2.Application.Students;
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
        long studentId, string schoolYear, string cycleCode, DateOnly absenceDate, CancellationToken ct = default)
    {
        await using DbContextLease lease = ambient.Lease();
        return await ReadSnapshotAsync(lease.Context, studentId, schoolYear, cycleCode, absenceDate, ct)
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
        Pencil2DbContext context, long studentId, string year, string cycle, DateOnly absenceDate, CancellationToken ct)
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
            .Where(row => row.StudentCode == student.Code && row.AbsenceDate == absenceDate && row.SchoolYear == year)
            .OrderBy(row => row.Id).ToListAsync(ct).ConfigureAwait(false);
        (DateOnly monthStart, DateOnly monthEnd) = MonthRange(absenceDate);
        List<AbsenceDay> monthDayRows = await context.AbsenceDays.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.StudentCode == student.Code && row.SchoolYear == year
                && row.AbsenceDate >= monthStart && row.AbsenceDate < monthEnd)
            .OrderBy(row => row.Id).ToListAsync(ct).ConfigureAwait(false);

        List<AbsenceDayCorrectionState> dayStates = dayRows.Select(ToState).ToList();
        List<AbsenceDayCorrectionState> monthDayStates = monthDayRows.Select(ToState).ToList();
        List<AbsenceDayCorrectionState> activeDays = dayStates.Where(row => row.DeletedAt is null).ToList();
        AbsenceDayCorrectionState? activeDay = activeDays.FirstOrDefault();

        string month = MonthText(absenceDate);
        List<Absence> monthlyCandidates = await context.Absences.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.StudentCode == student.Code && row.SchoolYear == year)
            .ToListAsync(ct).ConfigureAwait(false);
        List<MonthlyAbsenceCorrectionState> monthlyStates = monthlyCandidates
            .Where(row => AbsenceMonth.Canonicalize(row.Month) == month)
            .OrderBy(row => row.Id).Select(ToState).ToList();

        bool invalidActiveDay = activeDays.Count > 1 || activeDays.Any(row =>
            row.CycleCode != cycle || row.StudentId.HasValue && row.StudentId.Value != studentId);
        bool invalidMonthDay = monthDayStates.Any(row => row.DeletedAt is null && row.StudentId.HasValue
            && row.StudentId.Value != studentId);
        bool invalidMonth = monthlyStates.Any(row => row.DeletedAt is null && row.CycleCode != cycle)
            || monthlyStates.Any(row => row.DeletedAt is null && row.StudentId.HasValue
                && row.StudentId.Value != studentId)
            || monthlyStates.Where(row => row.DeletedAt is null)
                .GroupBy(row => row.AbsenceType).Any(group => group.Count() > 1);
        if (invalidActiveDay || invalidMonthDay || invalidMonth)
        {
            throw Conflict();
        }

        string hash = AbsenceCorrection.Fingerprint(activeDay, dayStates, monthDayStates, monthlyStates);
        return new AbsenceCorrectionSnapshot(student.Id, student.Code, student.FullName,
            student.Section ?? string.Empty, year, cycle, absenceDate, activeDay, dayStates,
            monthDayStates, monthlyStates, hash);
    }

    private static async Task ApplyAsync(
        Pencil2DbContext context, AbsenceCorrectionRequest request, CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The absence correction requires a confirmed operation.");
        confirmation.RequireValid();
        RequireNoPendingChanges(context);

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

        var archivedStudent = await context.Students.AsNoTracking()
            .Where(student => student.Id == request.StudentId && student.ArchivedAt != null)
            .Select(student => new { student.Id, student.Code, student.ArchivedAt })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (archivedStudent?.ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForStudent(archivedStudent.Id, archivedStudent.Code, archivedAt);
        }
        EnsureChanged(snapshot.Day, request.ProposedDay);

        using AbsenceCorrectionPlan plan = AbsenceCorrectionPlan.Enter(context, request, confirmation, snapshot.Day);

        List<AbsenceDay> dayCandidates = await context.AbsenceDays.IgnoreQueryFilters()
            .Where(row => row.StudentCode == request.StudentCode && row.AbsenceDate == request.AbsenceDate
                && row.SchoolYear == request.SchoolYear).ToListAsync(ct).ConfigureAwait(false);
        List<Absence> monthlyCandidates = await context.Absences.IgnoreQueryFilters()
            .Where(row => row.StudentCode == request.StudentCode && row.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);
        RequireTrackedStateMatchesSnapshot(context, request, snapshot);

        AbsenceDay? currentDay = dayCandidates.SingleOrDefault(row => row.DeletedAt is null);
        List<Absence> monthlyRows = monthlyCandidates.Where(row => row.DeletedAt is null
            && row.CycleCode == request.CycleCode
            && AbsenceMonth.Canonicalize(row.Month) == MonthText(request.AbsenceDate)).ToList();
        if (currentDay?.Id != snapshot.Day?.Id
            || currentDay is not null && (currentDay.StudentId.HasValue && currentDay.StudentId.Value != request.StudentId
                || currentDay.CycleCode != request.CycleCode))
        {
            throw Conflict();
        }

        ApplyDaily(plan, context, currentDay, request);
        ApplyMonthly(plan, context, monthlyRows, request);
        plan.RegisterAudit();
        plan.RequirePendingEffectsUnchanged();
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
        confirmation.RequireValid();
    }

    /// <summary>
    /// The correction owns its save. Caller work that is already pending would either be
    /// persisted by that save or silently discarded; both are refused before any mutation.
    /// </summary>
    private static void RequireNoPendingChanges(Pencil2DbContext context)
    {
        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException(
                "The absence correction cannot run with other pending changes in the same unit of work.");
        }
    }

    /// <summary>
    /// A caller can pre-attach an unchanged-looking row with forged original/current values.
    /// EF returns that instance for the key query without refreshing it, so compare every
    /// tracked row in the correction scope with the independent no-tracking snapshot.
    /// </summary>
    private static void RequireTrackedStateMatchesSnapshot(Pencil2DbContext context,
        AbsenceCorrectionRequest request, AbsenceCorrectionSnapshot snapshot)
    {
        Dictionary<long, AbsenceDayCorrectionState> trustedDays =
            snapshot.MonthDayRows.ToDictionary(row => row.Id);
        Dictionary<long, MonthlyAbsenceCorrectionState> trustedMonthly =
            snapshot.MonthlyRows.ToDictionary(row => row.Id);
        string month = MonthText(request.AbsenceDate);

        foreach (EntityEntry<AbsenceDay> entry in context.ChangeTracker.Entries<AbsenceDay>())
        {
            AbsenceDay row = entry.Entity;
            if (row.Id != 0 && trustedDays.TryGetValue(row.Id, out AbsenceDayCorrectionState? trustedDay))
            {
                if (entry.State != EntityState.Unchanged
                    || !MatchesDay(entry.CurrentValues, trustedDay)
                    || !MatchesDay(entry.OriginalValues, trustedDay))
                {
                    throw Conflict();
                }
                continue;
            }
            if (IsMonthScope(row.StudentCode, row.SchoolYear, row.AbsenceDate, request))
            {
                throw Conflict();
            }
        }

        foreach (EntityEntry<Absence> entry in context.ChangeTracker.Entries<Absence>())
        {
            Absence row = entry.Entity;
            if (row.Id != 0 && trustedMonthly.TryGetValue(row.Id, out MonthlyAbsenceCorrectionState? trusted))
            {
                if (entry.State != EntityState.Unchanged
                    || !MatchesMonthly(entry.CurrentValues, trusted)
                    || !MatchesMonthly(entry.OriginalValues, trusted))
                {
                    throw Conflict();
                }
                continue;
            }
            if (IsMonthScope(row.StudentCode, row.SchoolYear, row.Month, request, month))
            {
                throw Conflict();
            }
        }
    }

    private static bool IsMonthScope(string studentCode, string schoolYear, DateOnly date,
        AbsenceCorrectionRequest request) =>
        studentCode == request.StudentCode && schoolYear == request.SchoolYear
        && date.Month == request.AbsenceDate.Month && date.Year == request.AbsenceDate.Year;

    private static bool IsMonthScope(string studentCode, string schoolYear, string storedMonth,
        AbsenceCorrectionRequest request, string month) =>
        studentCode == request.StudentCode && schoolYear == request.SchoolYear
        && AbsenceMonth.Canonicalize(storedMonth) == month;

    private static bool MatchesDay(PropertyValues values, AbsenceDayCorrectionState expected) =>
        Equals(values[nameof(AbsenceDay.StudentId)], expected.StudentId)
        && Equals(values[nameof(AbsenceDay.StudentCode)], expected.StudentCode)
        && Equals(values[nameof(AbsenceDay.AbsenceDate)], expected.AbsenceDate)
        && Equals(values[nameof(AbsenceDay.IsFullDay)], expected.IsFullDay)
        && Equals(values[nameof(AbsenceDay.Slots)], expected.Slots)
        && Equals(values[nameof(AbsenceDay.Hours)], expected.Hours)
        && Equals(values[nameof(AbsenceDay.AbsenceType)], expected.AbsenceType)
        && Equals(values[nameof(AbsenceDay.Reason)], expected.Reason)
        && Equals(values[nameof(AbsenceDay.Source)], expected.Source)
        && Equals(values[nameof(AbsenceDay.SchoolYear)], expected.SchoolYear)
        && Equals(values[nameof(AbsenceDay.CycleCode)], expected.CycleCode)
        && Equals(values[nameof(AbsenceDay.DeletedAt)], expected.DeletedAt)
        && Equals(values[nameof(AbsenceDay.CreatedAt)], expected.CreatedAt);

    private static bool MatchesMonthly(PropertyValues values, MonthlyAbsenceCorrectionState expected) =>
        Equals(values[nameof(Absence.StudentId)], expected.StudentId)
        && Equals(values[nameof(Absence.StudentCode)], expected.StudentCode)
        && Equals(values[nameof(Absence.AbsenceDate)], expected.AbsenceDate)
        && Equals(values[nameof(Absence.Month)], expected.Month)
        && Equals(values[nameof(Absence.AbsenceType)], expected.AbsenceType)
        && Equals(values[nameof(Absence.Hours)], expected.Hours)
        && Equals(values[nameof(Absence.Days)], expected.Days)
        && Equals(values[nameof(Absence.Reason)], expected.Reason)
        && Equals(values[nameof(Absence.SchoolYear)], expected.SchoolYear)
        && Equals(values[nameof(Absence.CycleCode)], expected.CycleCode)
        && Equals(values[nameof(Absence.DeletedAt)], expected.DeletedAt)
        && Equals(values[nameof(Absence.CreatedAt)], expected.CreatedAt);

    private static void ApplyDaily(AbsenceCorrectionPlan plan, Pencil2DbContext context,
        AbsenceDay? current, AbsenceCorrectionRequest request)
    {
        if (request.ProposedDay is null)
        {
            if (current is null || current.DeletedAt is not null)
            {
                throw Conflict();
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
        List<Absence> monthlyRows, AbsenceCorrectionRequest request)
    {
        foreach (AbsenceMonthlyImpact impact in request.ExpectedImpact)
        {
            List<Absence> active = monthlyRows.Where(row => row.AbsenceType == impact.Type).ToList();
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
                    StudentId = request.StudentId,
                    StudentCode = request.StudentCode,
                    Month = MonthText(request.AbsenceDate),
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

    private static (DateOnly Start, DateOnly End) MonthRange(DateOnly date)
    {
        DateOnly start = new(date.Year, date.Month, 1);
        return (start, start.AddMonths(1));
    }

    private static string MonthText(DateOnly date) => date.Month.ToString(CultureInfo.InvariantCulture);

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
