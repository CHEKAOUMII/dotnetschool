using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;

namespace Pencil2.Application.Absences;

public sealed record AbsenceDayCorrectionState(
    long Id, long? StudentId, string StudentCode, DateOnly AbsenceDate, bool IsFullDay,
    string Slots, double Hours, AbsenceType AbsenceType, string? Reason, string Source,
    string SchoolYear, string? CycleCode, DateTime? DeletedAt, DateTime CreatedAt);

public sealed record MonthlyAbsenceCorrectionState(
    long Id, long? StudentId, string StudentCode, DateOnly? AbsenceDate, string Month,
    AbsenceType AbsenceType, double Hours, double Days, string? Reason, string SchoolYear,
    string? CycleCode, DateTime? DeletedAt, DateTime CreatedAt);

public sealed record AbsenceCorrectionSnapshot(
    long StudentId, string StudentCode, string StudentName, string Section,
    string SchoolYear, string CycleCode, DateOnly AbsenceDate,
    AbsenceDayCorrectionState? Day,
    IReadOnlyList<AbsenceDayCorrectionState> DayRows,
    IReadOnlyList<AbsenceDayCorrectionState> MonthDayRows,
    IReadOnlyList<MonthlyAbsenceCorrectionState> MonthlyRows,
    string StateHash);

public sealed record AbsenceDayCorrectionProposal(
    bool IsFullDay, string Slots, double Hours, AbsenceType AbsenceType, string? Reason);

public sealed record AbsenceCorrectionRequest(
    long StudentId, string StudentCode, string SchoolYear, string CycleCode, string Section,
    DateOnly AbsenceDate, long? ExpectedDayId, string ExpectedStateHash,
    IReadOnlyList<AbsenceMonthlyImpact> ExpectedImpact,
    AbsenceDayCorrectionProposal? ProposedDay,
    string Reason);

public sealed record AbsenceMonthlyImpact(
    AbsenceType Type, double OldHours, double OldDays, double NewHours, double NewDays);

public interface IAbsenceCorrectionStore
{
    Task<AbsenceCorrectionSnapshot?> ReadSnapshotAsync(
        long studentId, string schoolYear, string cycleCode, DateOnly absenceDate, CancellationToken ct = default);
    Task CorrectAsync(AbsenceCorrectionRequest request, CancellationToken ct = default);
}

public static class AbsenceCorrection
{
    public const string Operation = "absence-day.correct";

    public static string Fingerprint(
        AbsenceDayCorrectionState? day, IReadOnlyList<AbsenceDayCorrectionState> dayRows,
        IReadOnlyList<AbsenceDayCorrectionState> monthDayRows,
        IReadOnlyList<MonthlyAbsenceCorrectionState> monthlyRows)
    {
        ArgumentNullException.ThrowIfNull(dayRows);
        ArgumentNullException.ThrowIfNull(monthDayRows);
        ArgumentNullException.ThrowIfNull(monthlyRows);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Day = day,
            DayRows = dayRows.OrderBy(row => row.Id).ToArray(),
            MonthDayRows = monthDayRows.OrderBy(row => row.Id).ToArray(),
            MonthlyRows = monthlyRows.OrderBy(row => row.Id).ToArray(),
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static CorrectionOperation For(AbsenceCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.StudentId, request.StudentCode, request.SchoolYear, request.CycleCode,
            request.Section, request.AbsenceDate, request.ExpectedDayId, request.ExpectedStateHash, request.ProposedDay,
            request.ExpectedImpact,
        });
        string entityId = string.Concat(
            request.StudentId.ToString(CultureInfo.InvariantCulture), ":",
            request.AbsenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return new CorrectionOperation(Operation, request.SchoolYear, request.CycleCode,
            Capability.AbsencesWrite,
            new CorrectionTarget("AbsenceDay", entityId, request.Section,
                Convert.ToHexString(SHA256.HashData(bytes)), SectionSpecified: true));
    }

    public static void Validate(AbsenceCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.ExpectedImpact);
        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        if (request.StudentId <= 0 || string.IsNullOrWhiteSpace(request.StudentCode)
            || string.IsNullOrWhiteSpace(request.CycleCode) || string.IsNullOrWhiteSpace(request.Section)
            || string.IsNullOrWhiteSpace(request.ExpectedStateHash)
            || SchoolYearCalendar.FromDate(request.AbsenceDate) != request.SchoolYear)
        {
            throw new ArgumentException("The absence correction destination is invalid.", nameof(request));
        }

        if (request.ProposedDay is { } proposed)
        {
            if (!Enum.IsDefined(proposed.AbsenceType) || double.IsNaN(proposed.Hours)
                || double.IsInfinity(proposed.Hours) || proposed.Hours < 0 || proposed.Hours > 24
                || proposed.IsFullDay && (proposed.Hours != 0 || proposed.Slots.Length != 0)
                || !proposed.IsFullDay && proposed.Slots.Split(',', StringSplitOptions.RemoveEmptyEntries).Length > 11
                || proposed.Slots.Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Count()
                    != proposed.Slots.Split(',', StringSplitOptions.RemoveEmptyEntries).Length)
            {
                throw new ArgumentException("The proposed daily absence is invalid.", nameof(request));
            }

            string[] slots = proposed.Slots.Split(',', StringSplitOptions.RemoveEmptyEntries);
            string[] validSlots = ["8-9", "9-10", "10-11", "11-12", "12-13", "13-14",
                "14-15", "15-16", "16-17", "17-18", "18-19"];
            if (slots.Any(slot => !validSlots.Contains(slot, StringComparer.Ordinal))
                || slots.Length > 0 && proposed.Hours != slots.Length)
            {
                throw new ArgumentException("The proposed daily absence slots are invalid.", nameof(request));
            }
            if (string.IsNullOrWhiteSpace(proposed.Slots) && !proposed.IsFullDay && proposed.Hours <= 0)
            {
                throw new ArgumentException("A corrected absence must contain a day, slot, or legacy hours.", nameof(request));
            }
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);
    }

    public static AbsenceCorrectionRequest CreateRequest(AbsenceCorrectionSnapshot snapshot,
        AbsenceDayCorrectionProposal? proposedDay) => new(
            snapshot.StudentId, snapshot.StudentCode, snapshot.SchoolYear, snapshot.CycleCode,
            snapshot.Section, snapshot.AbsenceDate, snapshot.Day?.Id, snapshot.StateHash,
            CalculateImpact(snapshot, proposedDay), proposedDay, string.Empty);

    public static IReadOnlyList<AbsenceMonthlyImpact> CalculateImpact(AbsenceCorrectionSnapshot snapshot,
        AbsenceDayCorrectionProposal? proposed)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        List<AbsenceMonthlyImpact> impact = [];
        foreach (AbsenceType type in Enum.GetValues<AbsenceType>())
        {
            double oldHours = snapshot.MonthlyRows.Where(row => row.CycleCode == snapshot.CycleCode
                && row.DeletedAt is null && row.AbsenceType == type)
                .Sum(row => row.Hours);
            double oldDays = snapshot.MonthlyRows.Where(row => row.CycleCode == snapshot.CycleCode
                && row.DeletedAt is null && row.AbsenceType == type)
                .Sum(row => row.Days);
            double oldDayHours = snapshot.Day is { DeletedAt: null } oldDay && oldDay.AbsenceType == type ? oldDay.Hours : 0;
            double oldDayDays = snapshot.Day is { DeletedAt: null, IsFullDay: true } fullDay && fullDay.AbsenceType == type ? 1 : 0;
            double newDayHours = proposed is not null && proposed.AbsenceType == type ? proposed.Hours : 0;
            double newDayDays = proposed is { IsFullDay: true } && proposed.AbsenceType == type ? 1 : 0;
            bool hasStoredAggregate = snapshot.MonthlyRows.Any(row => row.CycleCode == snapshot.CycleCode
                && row.DeletedAt is null && row.AbsenceType == type);
            double totalHours;
            double totalDays;
            if (hasStoredAggregate)
            {
                totalHours = Math.Max(0, oldHours + newDayHours - oldDayHours);
                totalDays = Math.Max(0, oldDays + newDayDays - oldDayDays);
            }
            else
            {
                // With no imported aggregate, the stored monthly total is the sum of the
                // actual daily rows for the month. Replacing only the selected day keeps
                // the other days in the bucket instead of dropping them.
                double otherDayHours = snapshot.MonthDayRows
                    .Where(row => row.DeletedAt is null && row.CycleCode == snapshot.CycleCode
                        && row.AbsenceType == type && row.AbsenceDate != snapshot.AbsenceDate)
                    .Sum(row => row.Hours);
                double otherDayDays = snapshot.MonthDayRows
                    .Count(row => row.DeletedAt is null && row.CycleCode == snapshot.CycleCode
                        && row.AbsenceType == type && row.AbsenceDate != snapshot.AbsenceDate
                        && row.IsFullDay);
                totalHours = Math.Max(0, otherDayHours + newDayHours);
                totalDays = Math.Max(0, otherDayDays + newDayDays);
            }
            if (oldDayHours != newDayHours || oldDayDays != newDayDays)
            {
                impact.Add(new AbsenceMonthlyImpact(type, oldHours, oldDays, totalHours, totalDays));
            }
        }
        return impact;
    }
}
