// Session-facing providers owned by AppSession. Kept in Common/Session so the
// shell, navigation and feature view-models do not depend on the navigation file.

namespace Pencil2.App.Common.Session;

/// <summary>
/// One-click destination switch used by the import center: changes the session year
/// and/or cycle with one dirty-page check and one page refresh.
/// </summary>
public interface IDestinationSwitcher
{
    /// <summary>Switches year and/or cycle. False when the dirty-page guard cancels the switch.</summary>
    Task<bool> SwitchAsync(string? schoolYear, string? cycleCode, CancellationToken ct = default);
}

/// <summary>Active-cycle source owned by the settings module (M0); navigation only consumes it.</summary>
public interface ICycleProvider
{
    Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default);
    Task<string?> GetActiveAsync(CancellationToken ct = default);
    Task SetActiveAsync(string cycleCode, CancellationToken ct = default);
}

/// <summary>Active school-year source; shell and import center consume it.</summary>
public interface ISchoolYearProvider : Application.Staff.ISchoolYearProvider
{
    Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default);
    new Task<string?> GetActiveAsync(CancellationToken ct = default);

    Task<string?> Application.Staff.ISchoolYearProvider.GetActiveAsync(CancellationToken ct) =>
        GetActiveAsync(ct);

    Task SetActiveAsync(string schoolYear, CancellationToken ct = default);
    event Action<string>? ActiveYearChanged;
}

/// <summary>
/// Awaited work that must finish before a school-year switch completes (e.g. the
/// official stage rules of the new year). Handlers run inside
/// <see cref="ISchoolYearProvider.SetActiveAsync"/>, before
/// <see cref="ISchoolYearProvider.ActiveYearChanged"/> is raised, so pages the
/// shell re-opens after the switch already see the provisioned data.
/// </summary>
public interface ISchoolYearActivationHooks
{
    void AddActivationHandler(Func<string, CancellationToken, Task> handler);
}

/// <summary>Requested destination: null field means "keep the current value".</summary>
public readonly record struct SessionDestination(string? SchoolYear, string? CycleCode);

/// <summary>Typed outcome of one combined destination switch.</summary>
public enum DestinationSwitchStatus
{
    /// <summary>The destination was published; the shell reconciles selectors and the page.</summary>
    Applied,
    /// <summary>The request matched the published destination; nothing happened.</summary>
    Unchanged,
    /// <summary>Invalid or unauthorized destination; the original destination stays published.</summary>
    Rejected,
    /// <summary>Declined dirty-page prompt or cancellation before publication.</summary>
    Cancelled,
    /// <summary>Calendar/activation preparation failed; the original destination stays published.</summary>
    PreparationFailed,
    /// <summary>The destination was published but the post-publication route refresh failed.</summary>
    RefreshFailed,
}

public sealed record DestinationSwitchOutcome(
    DestinationSwitchStatus Status,
    string? SchoolYear = null,
    string? CycleCode = null,
    string? ReasonCode = null,
    Exception? Error = null);

/// <summary>
/// Combined year-and-cycle destination switch owned by the session. The dirty-page
/// prompt stays in the shell and is passed in as <paramref name="dirtyPagePrompt"/>.
/// The old destination stays published while calendar refresh and activation hooks
/// run; the complete pair is published once, only after preparation succeeds.
/// </summary>
public interface IDestinationSwitchCoordinator
{
    /// <summary>True while a switch is preparing (old destination still published). New outgoing-context work must be refused at admission.</summary>
    bool IsPreparing { get; }

    /// <summary>
    /// Raised once when preparation starts, while the old destination is still
    /// published. Distinct from the committed-context notification: pending import
    /// previews hang off this signal.
    /// </summary>
    event Action<SessionDestination>? DestinationPreparing;

    Task<DestinationSwitchOutcome> SwitchDestinationAsync(
        SessionDestination target,
        Func<CancellationToken, Task<bool>> dirtyPagePrompt,
        CancellationToken ct = default);
}

/// <summary>
/// Legacy adapter over plain <see cref="ICycleProvider"/>/<see cref="ISchoolYearProvider"/>
/// pairs that are not a coordinator: prompt first, then set year and/or cycle directly.
/// Used by the shell when the session object itself is not injected.
/// </summary>
public sealed class ProviderDestinationSwitchCoordinator(
    ICycleProvider? cycles,
    ISchoolYearProvider? schoolYears) : IDestinationSwitchCoordinator
{
    public bool IsPreparing => false;

    public event Action<SessionDestination>? DestinationPreparing
    {
        add { }
        remove { }
    }

    public async Task<DestinationSwitchOutcome> SwitchDestinationAsync(
        SessionDestination target,
        Func<CancellationToken, Task<bool>> dirtyPagePrompt,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dirtyPagePrompt);
        string? currentYear = schoolYears is null ? null : await schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        string? currentCycle = cycles is null ? null : await cycles.GetActiveAsync(ct).ConfigureAwait(true);
        string? targetYear = string.IsNullOrWhiteSpace(target.SchoolYear) ? null : target.SchoolYear.Trim();
        string? targetCycle = string.IsNullOrWhiteSpace(target.CycleCode) ? null : target.CycleCode.Trim();

        bool changeYear = targetYear is not null && schoolYears is not null
            && !string.Equals(currentYear, targetYear, StringComparison.OrdinalIgnoreCase);
        bool changeCycle = targetCycle is not null && cycles is not null
            && !string.Equals(currentCycle, targetCycle, StringComparison.OrdinalIgnoreCase);
        if (!changeYear && !changeCycle)
        {
            return new DestinationSwitchOutcome(DestinationSwitchStatus.Unchanged, currentYear, currentCycle);
        }

        if (!await dirtyPagePrompt(ct).ConfigureAwait(true))
        {
            return new DestinationSwitchOutcome(DestinationSwitchStatus.Cancelled, currentYear, currentCycle);
        }

        if (changeYear)
        {
            await schoolYears!.SetActiveAsync(targetYear!, ct).ConfigureAwait(true);
        }

        if (changeCycle)
        {
            await cycles!.SetActiveAsync(targetCycle!, ct).ConfigureAwait(true);
        }

        return new DestinationSwitchOutcome(
            DestinationSwitchStatus.Applied,
            changeYear ? targetYear : currentYear,
            changeCycle ? targetCycle : currentCycle);
    }
}
