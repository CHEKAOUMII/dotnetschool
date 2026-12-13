using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Calendar;

/// <summary>
/// Year close, reopen, and date management over the school-year calendar (D-SA1, Task 9).
/// Refreshes the shared snapshot after every change.
/// </summary>
public sealed class SchoolCalendarService
{
    public const int DefaultReopenDays = 7;
    private const int MaxReopenDays = 30;

    private readonly ISchoolYearCalendarRepository _repo;
    private readonly ISchoolCalendar _calendar;
    private readonly IActorProvider _actor;
    private readonly TimeProvider _clock;
    private bool DeferRefresh { get; init; }

    /// <summary>The owner of the surrounding transaction must refresh the shared snapshot after commit.</summary>
    [ReadOnlyOperation("Creates a service copy without accessing the repository. Each calendar change still authorizes the current actor.")]
    public SchoolCalendarService WithDeferredRefresh() =>
        new(_repo, _calendar, _actor, _clock) { DeferRefresh = true };

    private Task RefreshAsync(CancellationToken ct) =>
        DeferRefresh ? Task.CompletedTask : _calendar.RefreshAsync(ct);

    public SchoolCalendarService(
        ISchoolYearCalendarRepository repo,
        ISchoolCalendar calendar,
        IActorProvider actor,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _calendar = calendar;
        _actor = actor;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<SchoolYearCalendar> ReopenYearAsync(
        string schoolYear, string reason, DateTime? until = null, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BusinessRuleException(
                "سبب إعادة الفتح مطلوب", SchoolCalendarErrorCodes.ReopenReasonRequired);
        }

        DateTime now = _clock.GetUtcNow().UtcDateTime;
        DateTime resolvedUntil = until ?? now.AddDays(DefaultReopenDays);
        if (resolvedUntil <= now)
        {
            throw new BusinessRuleException(
                "تاريخ انتهاء إعادة الفتح يجب أن يكون في المستقبل",
                SchoolCalendarErrorCodes.ReopenUntilInvalid);
        }

        if (resolvedUntil > now.AddDays(MaxReopenDays))
        {
            resolvedUntil = now.AddDays(MaxReopenDays);
        }

        string year = schoolYear.Trim();
        await _repo.ReopenAsync(year, actor.UserId, now, resolvedUntil, reason.Trim(), ct)
            .ConfigureAwait(false);
        await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
        return (await _repo.GetByYearAsync(year, CancellationToken.None).ConfigureAwait(false))!;
    }

    public async Task<SchoolYearCalendar> CloseYearAsync(string schoolYear, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);

        string year = schoolYear.Trim();
        SchoolYearCalendar? existing = await _repo.GetByYearAsync(year, ct).ConfigureAwait(false);
        if (existing?.ClosedAt.HasValue == true && !existing.ReopenUntil.HasValue)
        {
            return existing;
        }

        DateTime now = _clock.GetUtcNow().UtcDateTime;
        await _repo.CloseAsync(year, now, ct).ConfigureAwait(false);
        await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
        return (await _repo.GetByYearAsync(year, CancellationToken.None).ConfigureAwait(false))!;
    }

    public async Task<SchoolYearCalendar> UpdateYearDatesAsync(
        string schoolYear, DateOnly startDate, DateOnly endDate, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.SchoolSettingsWrite);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        if (startDate >= endDate)
        {
            throw new BusinessRuleException(
                "تاريخ بداية الموسم يجب أن يكون قبل تاريخ النهاية",
                SchoolCalendarErrorCodes.InvalidYearDates);
        }

        string year = schoolYear.Trim();
        SchoolYearCalendar? existing = await _repo.GetByYearAsync(year, ct).ConfigureAwait(false);
        if (existing?.ClosedAt.HasValue == true)
        {
            throw new BusinessRuleException(
                "تواريخ الموسم المغلق لا تقبل التعديل", SchoolCalendarErrorCodes.YearDatesLocked);
        }

        SchoolYearCalendar updated = existing is null
            ? new SchoolYearCalendar(year, startDate, endDate)
            : existing with { StartDate = startDate, EndDate = endDate };
        SchoolYearCalendar saved = await _repo.SaveAsync(updated, ct).ConfigureAwait(false);
        await RefreshAsync(ct).ConfigureAwait(false);
        return saved;
    }
}
