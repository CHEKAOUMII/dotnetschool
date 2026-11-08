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
